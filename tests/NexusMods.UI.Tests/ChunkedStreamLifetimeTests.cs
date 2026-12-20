using System.Buffers;
using System.Collections.Concurrent;
using System.Reflection;
using NexusMods.Paths;
using NexusMods.Sdk.IO;

namespace NexusMods.UI.Tests;

public sealed class ChunkedStreamLifetimeTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private sealed class Lease(int size) : IMemoryOwner<byte>
    {
        private int _returns;
        public int Returns => Volatile.Read(ref _returns);
        public Memory<byte> Memory { get; } = new byte[size];
        public bool ThrowOnReturn { get; set; }

        public void Dispose()
        {
            Interlocked.Increment(ref _returns);
            if (ThrowOnReturn) throw new IOException("Return failed");
        }
    }

    private sealed class CountingPool : MemoryPool<byte>
    {
        public readonly ConcurrentQueue<Lease> Leases = new();
        public override int MaxBufferSize => int.MaxValue;

        public override IMemoryOwner<byte> Rent(int minBufferSize = -1)
        {
            var owner = new Lease(Math.Max(1, minBufferSize));
            Leases.Enqueue(owner);
            return owner;
        }

        public void VerifyReturns(int count)
        {
            Assert.Equal(count, Leases.Count);
            Assert.All(Leases, owner => Assert.Equal(1, owner.Returns));
        }

        protected override void Dispose(bool disposing) { }
    }

    private sealed class Source : IChunkedStreamSource, IDisposable
    {
        private int _disposed;
        public int Disposals => Volatile.Read(ref _disposed);
        public bool FailRead { get; set; }
        public Func<ulong, CancellationToken, Task>? BeforeRead { get; set; }
        public Size Size => Size.FromLong(2);
        public ulong ChunkCount => 2;
        public ulong GetOffset(ulong chunkIndex) => chunkIndex;
        public int GetChunkSize(ulong chunkIndex) => 1;

        public void ReadChunk(Span<byte> buffer, ulong chunkIndex)
        {
            if (FailRead) throw new IOException("Read failed");
            buffer[0] = (byte)(chunkIndex + 1);
        }

        public async Task ReadChunkAsync(Memory<byte> buffer, ulong chunkIndex, CancellationToken token = default)
        {
            if (BeforeRead is not null) await BeforeRead(chunkIndex, token).ConfigureAwait(false);
            ReadChunk(buffer.Span, chunkIndex);
        }

        public void Dispose() => Interlocked.Increment(ref _disposed);
    }

    private static ChunkedStream<Source> Open(Source source, CountingPool pool, int preFetch = 0)
    {
        // Replace only this stream's private pool. No process-wide hook or change to the public SDK.
        var stream = new ChunkedStream<Source>(source, capacity: 1, preFetch: preFetch);
        var field = typeof(ChunkedStream<Source>).GetField("_pool", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        field.SetValue(stream, pool);
        return stream;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedReadReturnsItsBufferAndCanRetry(bool useAsync)
    {
        using var pool = new CountingPool();
        var source = new Source { FailRead = true };
        using var stream = Open(source, pool);
        if (useAsync)
            await Assert.ThrowsAsync<IOException>(() => stream.ReadAsync(new byte[1]).AsTask());
        else
            Assert.Throws<IOException>(() => stream.ReadByte());
        pool.VerifyReturns(1);
        Assert.Equal(0, stream.Position);
        source.FailRead = false;
        Assert.Equal(1, stream.ReadByte());
        stream.Dispose();
        pool.VerifyReturns(2);
        Assert.Equal(1, source.Disposals);
    }

    [Fact]
    public async Task CancellationDuringSourceReadReturnsTheLease()
    {
        using var pool = new CountingPool();
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Source
        {
            BeforeRead = (_, token) =>
            {
                started.SetResult();
                return Task.Delay(Timeout, token);
            },
        };
        using var stream = Open(source, pool);
        var read = stream.ReadAsync(new byte[1], cancellation.Token).AsTask();
        await started.Task.WaitAsync(Timeout);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(Timeout));
        Assert.Equal(0, stream.Position);
        pool.VerifyReturns(1);
        source.BeforeRead = null;
        Assert.Equal(1, await stream.ReadAsync(new byte[1]));
        await stream.DisposeAsync();
        pool.VerifyReturns(2);
        Assert.Equal(1, source.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BrokenPrefetchReportsOnceThenAllowsANewRead(bool cancelled)
    {
        using var pool = new CountingPool();
        var attempts = 0;
        var source = new Source
        {
            BeforeRead = (index, _) =>
            {
                if (index != 1 || Interlocked.Increment(ref attempts) != 1) return Task.CompletedTask;
                return cancelled ? Task.FromCanceled(new CancellationToken(true)) : Task.FromException(new IOException("Prefetch failed"));
            },
        };
        using var stream = Open(source, pool, preFetch: 2);
        var buffer = new byte[1];
        Assert.Equal(1, await stream.ReadAsync(buffer));
        if (cancelled)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.ReadAsync(buffer).AsTask());
        else
            await Assert.ThrowsAsync<IOException>(() => stream.ReadAsync(buffer).AsTask());
        Assert.Equal(1, stream.Position);
        Assert.Equal(1, await stream.ReadAsync(buffer));
        Assert.Equal(2, buffer[0]);
        Assert.Equal(2, attempts);
        stream.Dispose();
        pool.VerifyReturns(3);
        Assert.Equal(1, source.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingWaitsForThePrefetchToStopBeforeReturningItsBuffer(bool useAsync)
    {
        using var pool = new CountingPool();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new Source
        {
            BeforeRead = async (index, token) =>
            {
                if (index != 1) return;
                using var registration = token.Register(() => stopped.TrySetResult());
                started.SetResult();
                await finish.Task.WaitAsync(Timeout).ConfigureAwait(false);
            },
        };
        using var stream = Open(source, pool, preFetch: 2);
        Assert.Equal(1, await stream.ReadAsync(new byte[1]));
        await started.Task.WaitAsync(Timeout);
        var disposal = useAsync ? stream.DisposeAsync().AsTask() : Task.Run(stream.Dispose);
        try
        {
            await Task.WhenAny(stopped.Task, disposal).WaitAsync(Timeout);
            Assert.True(stopped.Task.IsCompletedSuccessfully);
            Assert.False(disposal.IsCompleted);
            Assert.Equal(0, source.Disposals);
            Assert.All(pool.Leases, owner => Assert.Equal(0, owner.Returns));
        }
        finally
        {
            finish.TrySetResult();
            await disposal.WaitAsync(Timeout);
        }

        await stream.DisposeAsync();
        stream.Dispose();
        pool.VerifyReturns(2);
        Assert.Equal(1, source.Disposals);
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => stream.ReadAsync(new byte[1]).AsTask());
    }

    [Fact]
    public async Task ReturningOneBrokenBufferDoesNotSkipOtherResources()
    {
        using var pool = new CountingPool();
        var source = new Source();
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.BeforeRead = (index, _) =>
        {
            if (index == 1) loaded.TrySetResult();
            return Task.CompletedTask;
        };
        using var stream = Open(source, pool, preFetch: 2);
        Assert.Equal(1, await stream.ReadAsync(new byte[1]));
        await loaded.Task.WaitAsync(Timeout);
        Assert.Equal(2, pool.Leases.Count);
        pool.Leases.First().ThrowOnReturn = true;
        var error = Assert.Throws<IOException>(() => stream.Dispose());
        Assert.Equal("Return failed", error.Message);
        stream.Dispose();
        pool.VerifyReturns(2);
        Assert.Equal(1, source.Disposals);
    }
}
