using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.App.UI.Workbench;
using NexusMods.Networking.ModUpdates;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

internal interface IUpdateQueue
{
    PendingBatch[] Pending();
    int ReadyCount(PendingBatch batch);
    Task DiscardAsync(Guid id);
    Task<ModChoice[]> ResumePlanAsync(PendingBatch pending, CancellationToken token);
    Task<ModRelease> FetchAsync(NexusModsFileMetadata.ReadOnly newest, CancellationToken token,
        IProgress<(long Bytes, long Total)>? progress = null, Action<Action<string>?>? waiting = null);
    Task<UpdateResult> UpdateBatchAsync(IReadOnlyList<ModChoice> confirmed,
        bool removeOld, bool checkpoints, CancellationToken token,
        Func<NexusModsFileMetadata.ReadOnly, int, int, CancellationToken, Task<ModRelease>>? download = null,
        Action? preparing = null, BatchOptions? options = null);
}
