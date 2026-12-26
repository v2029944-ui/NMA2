using System.Security.Cryptography;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PackageCoverQueueTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private static TaskCompletionSource Barrier() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static RePackageRead Accepted(RePackageCover cover)
    {
        var digest = Convert.ToHexStringLower(SHA256.HashData("image"u8));
        var first = new RePackageEntry(0, "one.jpg", ReEntryKind.File, 5, digest);
        var second = new RePackageEntry(1, "two.png", ReEntryKind.File, 5, digest);
        var tree = new RePackageTree(Convert.ToHexStringLower(SHA256.HashData("package"u8)), [first, second], true);
        return new RePackageRead(cover.Attach(tree, CancellationToken.None), RePackageReadStatus.Complete, 220, 2, 10);
    }

    [Fact]
    public async Task TheSameCoverWaitsForCleanupAndCancellingAnotherWaiterDoesNotCancelItsRetry()
    {
        var started = Barrier();
        var revoking = Barrier();
        var cleanup = Barrier();
        var calls = 0;
        var active = 0;
        var overlapped = 0;
        async Task<ReadOnlyMemory<byte>> FetchAsync(RePackageEntry entry, CancellationToken token)
        {
            Assert.Equal(0, entry.Ordinal);
            if (Interlocked.Increment(ref active) != 1) Interlocked.Increment(ref overlapped);
            try
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    using var registration = token.Register(() => revoking.TrySetResult());
                    started.SetResult();
                    await cleanup.Task.WaitAsync(Guard);
                    token.ThrowIfCancellationRequested();
                }

                return "image"u8.ToArray();
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }

        var result = Accepted(new RePackageCover(Guard, FetchAsync));
        var firstImage = result.Tree.Entries[0].ReadCoverAsync;
        var another = result.Tree.Entries[1].ReadCoverAsync;
        Assert.NotNull(firstImage);
        Assert.NotNull(another);
        using var initial = new CancellationTokenSource();
        using var waiter = new CancellationTokenSource();
        var abandoned = firstImage(initial.Token).AsTask();
        Task<ReadOnlyMemory<byte>> retry;
        try
        {
            await started.Task.WaitAsync(Guard);
            initial.Cancel();
            await revoking.Task.WaitAsync(Guard);
            var queued = firstImage(waiter.Token).AsTask();
            retry = firstImage(CancellationToken.None).AsTask();
            waiter.Cancel();
            var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued.WaitAsync(Guard));
            Assert.Equal(waiter.Token, cancelled.CancellationToken);
            await Assert.ThrowsAsync<IOException>(() => another(CancellationToken.None).AsTask().WaitAsync(Guard));
            Assert.False(abandoned.IsCompleted);
            Assert.False(retry.IsCompleted);
            Assert.Equal(1, Volatile.Read(ref calls));
        }
        finally
        {
            cleanup.TrySetResult();
        }

        var revoked = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned.WaitAsync(Guard));
        Assert.Equal(initial.Token, revoked.CancellationToken);
        Assert.Equal("image"u8.ToArray(), (await retry.WaitAsync(Guard)).ToArray());
        Assert.Equal(2, Volatile.Read(ref calls));
        Assert.Equal(0, Volatile.Read(ref active));
        Assert.Equal(0, Volatile.Read(ref overlapped));
    }

    [Fact]
    public async Task AQueuedReadSharesTheDeadlineWithoutInvalidatingTheAcceptedInventory()
    {
        var started = Barrier();
        var expired = Barrier();
        var cleanup = Barrier();
        var calls = 0;
        async Task<ReadOnlyMemory<byte>> FetchAsync(RePackageEntry entry, CancellationToken token)
        {
            Assert.Equal("one.jpg", entry.Name);
            Interlocked.Increment(ref calls);
            using var registration = token.Register(() => expired.TrySetResult());
            started.SetResult();
            await cleanup.Task.WaitAsync(Guard);
            return "image"u8.ToArray();
        }

        var result = Accepted(new RePackageCover(TimeSpan.FromSeconds(2), FetchAsync));
        var tree = result.Tree;
        var read = tree.Entries[0].ReadCoverAsync;
        Assert.NotNull(read);
        var first = read(CancellationToken.None).AsTask();
        try
        {
            await started.Task.WaitAsync(Guard);
            var queued = read(CancellationToken.None).AsTask();
            await expired.Task.WaitAsync(Guard);
            var failure = await Assert.ThrowsAsync<TimeoutException>(() => queued.WaitAsync(Guard));
            Assert.True(queued.IsFaulted);
            Assert.DoesNotContain("one.jpg", failure.Message, StringComparison.Ordinal);
            Assert.False(first.IsCompleted);
            Assert.Equal(1, Volatile.Read(ref calls));
        }
        finally
        {
            cleanup.TrySetResult();
        }

        await Assert.ThrowsAsync<TimeoutException>(() => first.WaitAsync(Guard));
        Assert.True(first.IsFaulted);
        await Assert.ThrowsAsync<TimeoutException>(() => read(CancellationToken.None).AsTask().WaitAsync(Guard));
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Same(tree, result.Tree);
        Assert.True(result.Tree.Complete);
        Assert.Equal(RePackageReadStatus.Complete, result.Status);
        Assert.Equal(220L, result.SourceBytes);
        Assert.Equal(2, result.EntryCount);
        Assert.Equal(10L, result.ExpandedBytes);
        Assert.Equal(new[] { "one.jpg", "two.png" }, result.Tree.Entries.Select(entry => entry.Name));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData("package"u8)), result.Tree.Sha256);
    }
}
