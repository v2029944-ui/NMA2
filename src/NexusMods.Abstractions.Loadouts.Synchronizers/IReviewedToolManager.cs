using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>Optional interactive review of the configuration before launch and when ingesting tool changes.</summary>
public interface IReviewedToolManager
{
    Task RunReviewedAsync(ITool tool, Loadout.ReadOnly profile, IJobMonitor monitor,
        Func<PluginOrderPreview, Task<bool>> confirm, CancellationToken token)
        => RunReviewedAsync(tool, profile, monitor, confirm, null, token);

    Task RunReviewedAsync(ITool tool, Loadout.ReadOnly profile, IJobMonitor monitor,
        Func<PluginOrderPreview, Task<bool>> confirm, Func<GameInstallation, Task<bool>>? beforeStart,
        CancellationToken token);
}
