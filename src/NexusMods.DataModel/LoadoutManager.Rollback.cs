using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.DatomIterators;
using NexusMods.MnemonicDB.Abstractions.Internals;
using NexusMods.MnemonicDB.Abstractions.ValueSerializers;

namespace NexusMods.DataModel;

internal partial class LoadoutManager
{
    // Rehydrate only the old installation tree. Do not rerun an installer or rewind
    // other changes to the profile. The caller assigns today's priority and enabled flag.
    private static EntityId RestoreGroup(ITransaction tx, IDb previous, LoadoutReplacement change,
        EntityId parent, CancellationToken token)
    {
        if (change.RestoreGroup is not { } source)
            throw new InvalidOperationException("Missing restoration source");
        var link = LibraryLinkedLoadoutItem.Load(previous, source);
        if (!link.IsValid() || link.LibraryItemId != change.Replacement ||
            link.AsLoadoutItem().LoadoutId != change.Profile || link.AsLoadoutItem().ParentId.Value != parent)
            throw new InvalidOperationException("Incorrect restoration source");

        var ids = new Dictionary<EntityId, EntityId>();
        var pending = new Stack<EntityId>();
        pending.Push(source.Value);
        while (pending.TryPop(out var id))
        {
            token.ThrowIfCancellationRequested();
            if (!ids.TryAdd(id, tx.TempId())) throw new InvalidOperationException("Invalid installation tree");
            foreach (var child in LoadoutItem.FindByParent(previous, id))
            {
                if (child.LoadoutId != change.Profile)
                    throw new InvalidOperationException("Cross-profile installation");
                pending.Push(child.Id);
            }
        }

        var disabled = previous.AttributeCache.GetAttributeId(LoadoutItem.Disabled.Id);
        EntityId Remap(EntityId id) => ids.GetValueOrDefault(id, id);
        var remap = Remap;
        foreach (var (original, restored) in ids)
        {
            token.ThrowIfCancellationRequested();
            foreach (var datom in previous.Get(original))
            {
                if (original == source.Value && datom.A == disabled) continue;
                var value = datom.ValueSpan.ToArray();
                datom.Prefix.ValueTag.Remap(value, remap);
                tx.Add(restored, datom.A, datom.Prefix.ValueTag, value);
            }
        }
        return ids[source.Value];
    }
}
