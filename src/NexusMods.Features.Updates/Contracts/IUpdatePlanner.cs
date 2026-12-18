using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.App.UI.Workbench;
using NexusMods.Networking.ModUpdates;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

internal interface IUpdatePlanner
{
    bool SignedIn { get; }
    bool DirectDownload { get; }
    Task<ModChoice[]> ReadAsync(LoadoutId? profile, CancellationToken token);
    Task<(CacheUpdaterResultStatus Status, int Missing)> CheckOnlineAsync(LoadoutId? profile, CancellationToken token);
    Task PinAsync(ModRelease file, bool pinned);
    Task<ModRelation> RelateAsync(ModRelease primary, ModRelease partner, RelationKind kind,
        FollowRule mode, string? minimum = null);
    Task UnlinkAsync(ModRelation link);
    ModRelation[] Relations();
    BatchReview Preview(IEnumerable<ModChoice> requested, IEnumerable<ModChoice> catalog);
    Task<int> CleanConfirmedAsync(IReadOnlyList<ModChoice> confirmed, LoadoutId? profile, CancellationToken token);
}
