namespace NexusMods.Abstractions.Games;

/// <summary>Shares only concurrent reads. Leaving the last view revokes the worker before cancelling it.</summary>
internal sealed class SharedInspection<TKey, TResult>(Func<TKey, CancellationToken, Task<TResult>> run)
    where TKey : notnull
{
    private sealed class Request : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();

        internal Request(TKey key, Func<TKey, CancellationToken, Task<TResult>> read)
        {
            var token = _cancellation.Token;
            Work = Task.Run(() => read(key, token), token);
        }

        internal Task<TResult> Work { get; }
        internal List<CancellationToken> Consumers { get; } = [];
        internal Task CancelAsync() => _cancellation.CancelAsync();
        public void Dispose() => _cancellation.Dispose();
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<TKey, Request> _pending = [];

    public async Task<TResult> JoinAsync(TKey key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Request request;
        lock (_gate)
        {
            // Cancellation callbacks may reopen the same selection before the last awaiter runs its finally.
            if (!_pending.TryGetValue(key, out var current) || current.Work.IsCompleted ||
                current.Consumers.TrueForAll(static consumer => consumer.IsCancellationRequested))
            {
                request = new Request(key, run);
                _pending[key] = request;
            }
            else
            {
                request = current;
            }

            request.Consumers.Add(token);
        }

        try
        {
            var value = await request.Work.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return value;
        }
        finally
        {
            Release(key, request, token);
        }
    }

    private void Release(TKey key, Request request, CancellationToken token)
    {
        lock (_gate)
        {
            request.Consumers.Remove(token);
            if (request.Consumers.Count != 0) return;
            if (_pending.TryGetValue(key, out var current) && ReferenceEquals(request, current))
                _pending.Remove(key);
        }

        if (request.Work.IsCompleted)
        {
            _ = request.Work.Exception;
            request.Dispose();
            return;
        }

        // A worker may still hold a token registration while it closes a file or aborts an OS process.
        _ = Task.WhenAll(request.Work, request.CancelAsync()).ContinueWith(t =>
        {
            _ = t.Exception;
            request.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
