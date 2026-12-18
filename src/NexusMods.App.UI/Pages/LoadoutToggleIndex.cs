using System.Reactive.Linq;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Extensions;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.Query;
using R3;

namespace NexusMods.App.UI.Pages;

/// <summary>One live set of disabled items for a page, shared by mods and their parent collections.</summary>
internal sealed class LoadoutToggleIndex
{
    private readonly Observable<HashSet<EntityId>> _disabled;

    public LoadoutToggleIndex(IConnection connection)
    {
        _disabled = connection.Revisions
            .Where(static (db, index) => index == 0 || Changed(db))
            .Select(static db => db.Datoms(LoadoutItem.Disabled).Select(static datom => datom.E).ToHashSet())
            .ToObservable().Replay(1).RefCount();
    }

    private static bool Changed(IDb db)
    {
        var attribute = db.AttributeCache.GetAttributeId(LoadoutItem.Disabled.Id);
        foreach (var change in db.RecentlyAdded)
            if (change.A == attribute) return true;
        return false;
    }

    public Observable<bool> Disabled(EntityId collection) =>
        _disabled.Select(collection, static (disabled, id) => disabled.Contains(id)).DistinctUntilChanged();

    public Observable<bool?> Enabled(LoadoutItem.ReadOnly item)
    {
        var ancestors = item.GetThisAndParentIds().Select(static id => id.Value).ToArray();
        return _disabled.Select(ancestors, static (disabled, ids) =>
        {
            foreach (var id in ids)
                if (disabled.Contains(id)) return (bool?)false;
            return true;
        }).DistinctUntilChanged();
    }
}
