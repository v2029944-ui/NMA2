using Microsoft.Extensions.Hosting;

namespace NexusMods.Backend;

/// <summary>
/// Serialize settings transactions. A second write must see the entity created by the first.
/// The host stops services concurrently, so finish before any StopAsync can close the database.
/// </summary>
internal sealed class SettingsWriteQueue : IHostedLifecycleService
{
    private readonly Lock _gate = new();
    private Task _last = Task.CompletedTask;
    private bool _stopping;

    public ValueTask Enqueue(Func<Task> save)
    {
        lock (_gate)
        {
            if (_stopping) throw new InvalidOperationException("Settings are shutting down.");
            var previous = _last;
            // Each caller observes its own failure. A failed write must not block later changes.
            _last = Task.Run(async () =>
            {
                await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await save().ConfigureAwait(false);
            });
            return new ValueTask(_last);
        }
    }

    public Task FlushAsync()
    {
        lock (_gate) return _last;
    }

    public Task StoppingAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _stopping = true;
            return _last;
        }
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => StoppingAsync(cancellationToken);
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
