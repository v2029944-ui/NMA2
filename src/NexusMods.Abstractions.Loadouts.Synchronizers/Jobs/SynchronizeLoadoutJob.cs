using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Loadouts;
using R3;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>
/// Synchronize the loadout with the game folder,
/// any changes in the game folder will be added to the loadout,
/// and any new changes in the loadout will be applied to the game folder.
/// </summary>
public sealed record SynchronizeLoadoutJob(LoadoutId LoadoutId) : IJobDefinition<Unit>, IDisposable
{
    public BindableReactiveProperty<string> StatusMessage { get; } = new();

    public void Dispose() => StatusMessage.Dispose();

    public PluginOrderPreview? ApprovedOrder { get; init; }

    public void SetStatus(string message)
    {
        try
        {
            StatusMessage.Value = message;
        }
        catch (Exception)
        {
            // ignored
        }
    }
}
