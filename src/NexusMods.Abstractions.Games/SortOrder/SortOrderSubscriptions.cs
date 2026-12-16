using Microsoft.Extensions.Hosting;
using NexusMods.MnemonicDB.Abstractions;

namespace NexusMods.Abstractions.Games;

/// <summary>
/// Drain the last live query while the shared database is still running. By the time
/// the service provider disposes individual games, the query worker can be gone.
/// </summary>
internal sealed class SortOrderSubscriptions : IHostedLifecycleService
{
    private readonly Lock _gate = new();
    private readonly HashSet<SortOrderManager> _managers = [];
    private IConnection? _connection;
    private bool _stopping;

    public void Track(SortOrderManager manager, IConnection connection)
    {
        lock (_gate)
        {
            if (!_stopping)
            {
                _connection = connection;
                _managers.Add(manager);
                return;
            }
        }

        manager.Dispose();
    }

    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        SortOrderManager[] active;
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
            active = _managers.ToArray();
            _managers.Clear();
        }

        foreach (var manager in active) manager.Dispose();
        // Unsubscribing prevents future updates. HyperDuck may already be executing
        // a snapshot of the previous set of observers. Wait for its next pulse.
        if (_connection != null)
            await _connection.FlushQueries().WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => StoppingAsync(cancellationToken);
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
