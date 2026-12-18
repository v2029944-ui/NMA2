using System.Reactive;
using System.Reactive.Linq;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.DataModel.Diagnostics;

internal static class ProfileRevisions
{
    // Revisions is primed with the current snapshot and publishes during commit. An asynchronous
    // aggregate query can replay an old green result between a commit and its next refresh.
    public static IObservable<Unit> Observe(IConnection connection, LoadoutId id) => Observable.Defer(() =>
    {
        IDb? previous = null;
        return connection.Revisions.Where(current =>
        {
            var before = previous;
            previous = current;
            return before is null || Changed(before, current, id.Value);
        }).Select(_ => Unit.Default);
    });

    private static bool Changed(IDb before, IDb current, EntityId id)
    {
        // Match the entities in loadouts.TrackedEntitiesForLoadout. Deletions and moves need
        // the previous owner as well. Several changed attributes can belong to the same entity.
        EntityId? last = null;
        foreach (var datom in current.RecentlyAdded)
        {
            if (datom.E == last) continue;
            last = datom.E;
            if (datom.E == id || BelongsTo(current, datom.E, id) || BelongsTo(before, datom.E, id))
                return true;
        }
        return false;
    }

    private static bool BelongsTo(IDb db, EntityId entity, EntityId id)
    {
        var data = db.Get(entity);
        if (LoadoutItem.Loadout.TryGetValue(data, out var owner) ||
            LoadoutItemGroupPriority.Loadout.TryGetValue(data, out owner) ||
            SortOrder.Loadout.TryGetValue(data, out owner))
            return owner == id;

        return SortOrderItem.ParentSortOrder.TryGetValue(data, out var parent) &&
               SortOrder.Loadout.TryGetValue(db.Get(parent), out owner) && owner == id;
    }
}
