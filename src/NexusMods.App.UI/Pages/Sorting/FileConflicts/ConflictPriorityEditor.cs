using System.Runtime.InteropServices;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.App.UI.Pages.Sorting;

/// <summary>
/// The page owns one undo step. Keep the complete profile order, including rows hidden
/// by the conflict filter. Never undo a different move or a change in another tab.
/// </summary>
internal sealed class ConflictPriorityEditor(IConnection connection, ILoadoutManager manager, LoadoutId profile)
{
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Row(EntityId Id, EntityId Target, ConflictPriority Priority);
    private sealed record Move(Row[] Before, Row[] After);
    private Move? _last;
    private int _busy;

    internal bool CanUndo => _last != null && connection.Db.CanEditProfile(profile);

    private static Row[] Read(IDb db, LoadoutId id) =>
        LoadoutItemGroupPriority.FindByLoadout(db, id)
            .OrderBy(p => p.Priority)
            .Select(p => new Row(p.Id, p.TargetId.Value, p.Priority))
            .ToArray();

    internal async Task<bool> MoveAsync(LoadoutItemGroupPriorityId[] items, LoadoutItemGroupPriorityId? after)
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return false;
        try
        {
            var db = connection.Db;
            db.RequireWritableProfile(profile);
            var before = Read(db, profile);
            var selected = items.Select(x => x.Value).ToHashSet();
            var moving = before.Where(x => selected.Contains(x.Id)).ToArray();
            if (moving.Length == 0 || moving.Length != items.Length) return false;
            var remaining = before.Where(x => !selected.Contains(x.Id)).ToList();
            var position = after is { } anchor ? remaining.FindIndex(x => x.Id == anchor.Value) + 1 : 0;
            if (after != null && position == 0) return false;
            remaining.InsertRange(position, moving);
            if (remaining.SequenceEqual(before)) return true;

            _last = null;
            if (after.HasValue) await manager.ResolveFileConflicts(items, after.Value).ConfigureAwait(false);
            else await manager.LoseAllFileConflicts(items).ConfigureAwait(false);

            var applied = Read(connection.Db, profile);
            // The loadout manager assigns consecutive priorities to the complete profile.
            // A concurrent change makes this snapshot unsafe for undo.
            var expected = remaining.Select((row, index) => row with { Priority = ConflictPriority.From((ulong)index + 1) });
            if (!applied.SequenceEqual(expected)) return false;
            _last = new Move(before, applied);
            return true;
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    internal async Task<bool> UndoAsync()
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return false;
        try
        {
            var db = connection.Db;
            db.RequireWritableProfile(profile);
            if (_last is not { } move) return false;
            _last = null;
            if (!Read(db, profile).SequenceEqual(move.After)) return false;
            using var tx = connection.BeginTransaction();
            tx.ProtectProfile(db, profile);
            var restore = new Restore(profile, move);
            tx.Add(restore);
            await tx.Commit().ConfigureAwait(false);
            return restore.Applied;
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
    }

    private sealed class Restore(LoadoutId profile, Move move) : ITxFunction
    {
        public bool Applied { get; private set; }
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            if (!Read(basis, profile).SequenceEqual(move.After)) return;
            foreach (var row in move.Before)
                tx.Add(row.Id, LoadoutItemGroupPriority.Priority, row.Priority);
            Applied = true;
        }
    }
}
