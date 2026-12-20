using System.Buffers;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace NexusMods.Sdk.IO;

/// <summary>
/// A stream that reads data in chunks, caching the chunks in a cache and allowing
/// for random access to the chunks presented as a stream.
/// </summary>
public class ChunkedStream<T> : Stream where T : IChunkedStreamSource
{
    private ulong _position;
    private readonly T _source;
    private LightweightLRUCache<ulong, IMemoryOwner<byte>> _cache;
    private readonly MemoryPool<byte> _pool;
    private readonly Dictionary<ulong, PrefetchedChunk> _preFetchingTasks = new();
    private readonly int _preFetch;
    private readonly CancellationTokenSource _stopping = new();
    private readonly object _lifetime = new();
    private TaskCompletionSource? _readerFinished;
    private bool _reading;
    private bool _disposed;

    /// <summary>
    /// Main constructor, creates a new Chunked stream from the given source, and with an LRU cache of the given size. If preFetch is greater than 0,
    /// the stream will attempt to read ahead of any read requests by the given amount of chunks, this can be useful when the chunk source is slow or bursty,
    /// and chunks are small.
    /// </summary>
    public ChunkedStream(T source, int capacity = 16, int preFetch = 0)
    {
        _position = 0;
        _source = source;
        _pool = MemoryPool<byte>.Shared;
        _cache = new LightweightLRUCache<ulong, IMemoryOwner<byte>>(capacity);
        _preFetch = preFetch;
    }

    /// <inheritdoc />
    public override void Flush() { }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <inheritdoc />
    public override int Read(Span<byte> buffer)
    {
        BeginRead();
        try
        {
            if (_position >= _source.Size.Value) return 0;
            var index = FindChunkIndex(_position);
            return CopyChunk(GetChunk(index), index, buffer);
        }
        finally
        {
            EndRead();
        }
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        var memory = new Memory<byte>(buffer, offset, count);
        return ReadAsync(memory, cancellationToken).AsTask();
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        BeginRead();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_position >= _source.Size.Value) return 0;
            var index = FindChunkIndex(_position);
            var chunk = await GetChunkAsync(index, cancellationToken).ConfigureAwait(false);
            return CopyChunk(chunk, index, buffer.Span);
        }
        finally
        {
            EndRead();
        }
    }

    // Only the foreground reader may access the single cursor, mutable LRU
    // and pending reads until it has finished copying the selected bytes.
    private void BeginRead()
    {
        lock (_lifetime)
        {
            EnsureCursorAvailable();
            _reading = true;
        }
    }

    private void EnsureCursorAvailable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_reading) throw new InvalidOperationException("Another read is in progress.");
    }

    private void EndRead()
    {
        lock (_lifetime)
        {
            _reading = false;
            if (_readerFinished is not null)
            {
                _readerFinished.TrySetResult();
                Monitor.PulseAll(_lifetime);
            }
        }
    }

    private int CopyChunk(Memory<byte> chunk, ulong index, Span<byte> buffer)
    {
        var offset = (int)(_position - _source.GetOffset(index));
        chunk = chunk[.._source.GetChunkSize(index)];
        var count = Math.Min(buffer.Length, chunk.Length - offset);
        count = (int)Math.Min((ulong)count, _source.Size.Value - _position);
        chunk.Span.Slice(offset, count).CopyTo(buffer);
        _position += (ulong)count;
        Debug.Assert(_position <= _source.Size.Value, "Read more than the size of the stream");
        return count;
    }

    private sealed class PrefetchedChunk
    {
        private readonly object _gate = new();
        private ExceptionDispatchInfo? _failure;
        private bool _ready;

        public IMemoryOwner<byte>? Owner { get; private set; }
        public Task Completion { get; }

        public PrefetchedChunk(ChunkedStream<T> stream, ulong index, CancellationToken token) =>
            Completion = LoadAsync(stream, index, token);

        private async Task LoadAsync(ChunkedStream<T> stream, ulong index, CancellationToken token)
        {
            try
            {
                Owner = await stream.AllocateAndGetChunkAsync(index, token).ConfigureAwait(false);
            }
            catch (Exception error) when (IsRecoverable(error))
            {
                // Save the original stack for the reader. Unused read-ahead
                // failures are observed even when no one requests this chunk.
                _failure = ExceptionDispatchInfo.Capture(error);
            }
            finally
            {
                lock (_gate)
                {
                    _ready = true;
                    Monitor.PulseAll(_gate);
                }
            }
        }

        public void WaitForCompletion()
        {
            lock (_gate)
            {
                while (!_ready) Monitor.Wait(_gate);
            }
        }

        public IMemoryOwner<byte> GetOwner()
        {
            _failure?.Throw();
            return Owner!;
        }
    }

    private async ValueTask<Memory<byte>> GetChunkAsync(ulong index, CancellationToken token)
    {
        // Bound outstanding owners even if a seek skips whole prefetch windows.
        for (var i = index + 1; _preFetchingTasks.Count < _preFetch && i < index + (ulong)_preFetch; i++)
        {
            if (i >= _source.ChunkCount) break;
            if (_cache.TryGet(i, out _) || _preFetchingTasks.ContainsKey(i)) continue;
            _preFetchingTasks[i] = new PrefetchedChunk(this, i, token);
        }

        if (_cache.TryGet(index, out var memory)) return memory!.Memory;

        IMemoryOwner<byte> owner;
        if (_preFetchingTasks.TryGetValue(index, out var pending))
        {
            // Cancelling only the waiter leaves the owner with the stream.
            await pending.Completion.WaitAsync(token).ConfigureAwait(false);
            _preFetchingTasks.Remove(index);
            owner = pending.GetOwner();
        }
        else
        {
            owner = await AllocateAndGetChunkAsync(index, token).ConfigureAwait(false);
        }
        _cache.Add(index, owner);
        return owner.Memory;
    }

    private async Task<IMemoryOwner<byte>> AllocateAndGetChunkAsync(ulong index, CancellationToken token)
    {
        using var linked = token.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(token, _stopping.Token) : null;
        var cancellation = linked?.Token ?? _stopping.Token;
        cancellation.ThrowIfCancellationRequested();
        var chunkSize = _source.GetChunkSize(index);
        var owner = _pool.Rent(chunkSize);
        try
        {
            // A synchronous Dispose can wait on the caller's thread. Avoid
            // letting the source capture a context that it then needs to exit.
            if (SynchronizationContext.Current is not null || TaskScheduler.Current != TaskScheduler.Default)
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            await _source.ReadChunkAsync(owner.Memory[..chunkSize], index, cancellation).ConfigureAwait(false);
            return owner;
        }
        catch
        {
            owner.Dispose();
            throw;
        }
    }

    private Memory<byte> GetChunk(ulong index)
    {
        if (_cache.TryGet(index, out var memory)) return memory!.Memory;
        if (_preFetchingTasks.Remove(index, out var pending))
        {
            pending.WaitForCompletion();
            var prefetched = pending.GetOwner();
            _cache.Add(index, prefetched);
            return prefetched.Memory;
        }

        var chunkSize = _source.GetChunkSize(index);
        var owner = _pool.Rent(chunkSize);
        try
        {
            _source.ReadChunk(owner.Memory.Span[..chunkSize], index);
        }
        catch
        {
            owner.Dispose();
            throw;
        }

        _cache.Add(index, owner);
        return owner.Memory;
    }

    /// <summary>
    /// Performs a binary search of the chunks to find the chunk index that contains the given position.
    /// </summary>
    private ulong FindChunkIndex(ulong position)
    {
        ulong low = 0, high = _source.ChunkCount - 1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            var startOffset = _source.GetOffset(mid);

            ulong nextOffset;
            if (mid + 1 < _source.ChunkCount)
                nextOffset = _source.GetOffset(mid + 1);
            else
                nextOffset = _source.Size.Value;

            if (position >= startOffset && position < nextOffset)
                return mid;

            if (position < startOffset)
                high = mid - 1;
            else
                low = mid + 1;
        }
        throw new InvalidOperationException("Position out of range.");
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        lock (_lifetime)
        {
            EnsureCursorAvailable();
            _position = origin switch
            {
                SeekOrigin.Begin => (ulong)offset,
                SeekOrigin.Current => _position + (ulong)offset,
                SeekOrigin.End => _source.Size.Value + (ulong)offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin), origin, null),
            };
            return (long)_position;
        }
    }

    /// <summary>
    /// Not implemented as this is a read-only stream.
    /// </summary>
    /// <param name="value"></param>
    /// <exception cref="NotImplementedException"></exception>
    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    /// <summary>
    /// Not implemented as this is a read-only stream.
    /// </summary>
    /// <param name="buffer"></param>
    /// <param name="offset"></param>
    /// <param name="count"></param>
    /// <exception cref="NotImplementedException"></exception>
    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override bool CanRead => !Volatile.Read(ref _disposed);

    /// <inheritdoc />
    public override bool CanSeek => !Volatile.Read(ref _disposed);

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => (long)_source.Size.Value;

    /// <inheritdoc />
    public override long Position
    {
        get => (long)_position;
        set => Seek(value, SeekOrigin.Begin);
    }

    private bool StartClosing(out Task? reader)
    {
        lock (_lifetime)
        {
            reader = null;
            if (_disposed) return false;
            _disposed = true;
            if (_reading)
            {
                _readerFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                reader = _readerFinished.Task;
            }
            return true;
        }
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        try
        {
            if (!disposing || !StartClosing(out _)) return;
            try
            {
                _stopping.Cancel();
            }
            finally
            {
                lock (_lifetime)
                {
                    while (_reading) Monitor.Wait(_lifetime);
                }
                foreach (var pending in _preFetchingTasks.Values) pending.WaitForCompletion();
                ReleaseOwners();
            }
        }
        finally
        {
            base.Dispose(disposing);
        }
    }

    /// <inheritdoc/>
    public override async ValueTask DisposeAsync()
    {
        try
        {
            if (!StartClosing(out var reader)) return;
            try
            {
                await _stopping.CancelAsync().ConfigureAwait(false);
            }
            finally
            {
                if (reader is not null) await reader.ConfigureAwait(false);
                if (_preFetchingTasks.Count > 0)
                    await Task.WhenAll(_preFetchingTasks.Values.Select(p => p.Completion)).ConfigureAwait(false);
                ReleaseOwners();
            }
        }
        finally
        {
            await base.DisposeAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }
    }

    private static bool IsRecoverable(Exception error) =>
        error is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

    private void ReleaseOwners()
    {
        ExceptionDispatchInfo? failure = null;

        void Release(IDisposable? owner)
        {
            try
            {
                owner?.Dispose();
            }
            catch (Exception error) when (IsRecoverable(error))
            {
                failure ??= ExceptionDispatchInfo.Capture(error);
            }
        }

        foreach (var pending in _preFetchingTasks.Values) Release(pending.Owner);
        _preFetchingTasks.Clear();
        try
        {
            _cache.Dispose();
        }
        catch (Exception error) when (IsRecoverable(error))
        {
            failure ??= ExceptionDispatchInfo.Capture(error);
        }
        _stopping.Dispose();
        Release(_source as IDisposable);
        failure?.Throw();
    }
}
