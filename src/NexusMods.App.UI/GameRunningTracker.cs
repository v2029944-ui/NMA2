using System.Reactive.Linq;
using DynamicData;
using NexusMods.Abstractions.Games;
using NexusMods.Sdk.Jobs;

namespace NexusMods.App.UI;

/// <summary>
/// This class helps us efficiently identify whether a game is currently running.
/// </summary>
/// <remarks>
///     There are multiple places in the App where it's necessary to determine if
///     there is already a game running; however the necessary calculation for this
///     can be prohibitively expensive. Therefore we re-use the logic inside this class.
/// </remarks>
public sealed class GameRunningTracker : IDisposable
{
    private readonly IObservableCache<IJob, JobId> _running;
    private readonly IObservable<bool> _observable;

    /// <summary>
    /// Each subscriber receives the current state, including changes while no buttons were visible.
    /// </summary>
    public IObservable<bool> GetWithCurrentStateAsStarting() => _observable;

    public GameRunningTracker(IJobMonitor monitor)
    {
        _running = monitor.ObserveActiveJobs<IRunGameTool>().AsObservableCache(applyLocking: true);
        _observable = _running.CountChanged.Select(static count => count > 0).DistinctUntilChanged();
    }

    public void Dispose() => _running.Dispose();
}
