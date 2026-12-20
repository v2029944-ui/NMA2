using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Games;

namespace NexusMods.App.UI.Pages.Sorting;

/// <summary>A file may win without a priority row. Its own identity and parent are always authoritative.</summary>
internal sealed record FileConflictParticipant(EntityId FileId, EntityId GroupId, GamePath Path,
    string Name, EntityId? PriorityId, ulong Rank, bool IsOverride)
{
    internal static FileConflictParticipant? Read(IDb db, EntityId fileId, bool unranked)
    {
        var file = LoadoutItemWithTargetPath.Load(db, fileId);
        if (!file.IsValid()) return null;
        var item = file.AsLoadoutItem();
        if (!item.HasParent()) return null;
        var parent = LoadoutItem.Load(db, item.ParentId.Value);
        if (!parent.IsValid() || parent.LoadoutId != item.LoadoutId) return null;

        var overridden = parent.Contains(LoadoutOverridesGroup.OverridesFor);
        if (unranked)
            return new FileConflictParticipant(file.Id, parent.Id, file.TargetPath, parent.Name, null, 0, overridden);

        var priorities = LoadoutItemGroupPriority.FindByTarget(db, parent.Id)
            .Where(row => row.IsValid() && row.LoadoutId == item.LoadoutId)
            .Take(2).ToArray();
        if (priorities.Length != 1) return null;
        var priority = priorities[0];
        return new FileConflictParticipant(file.Id, parent.Id, file.TargetPath, parent.Name,
            priority.Id, priority.Priority.Value, overridden);
    }
}
