using NexusMods.Sdk.Loadouts;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>The callback runs before the job starts and with no transaction or installation lock held.</summary>
public interface IReviewedOrderService
{
    Task<bool> SynchronizeReviewedAsync(LoadoutId id, Func<PluginOrderPreview, Task<bool>> confirm);
}
