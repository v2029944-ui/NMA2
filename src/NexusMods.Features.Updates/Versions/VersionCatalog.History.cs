using Microsoft.Extensions.DependencyInjection;
using NexusMods.Sdk.Localization;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

internal sealed partial class VersionCatalog
{
    public UpdateHistory[] History() => UpdateRecords.All<UpdateHistory>(connection.Db, UpdateRecords.History)
        .OrderByDescending(x => x.Time).ToArray();

    private static bool CanChangeRelation(IDb db, ModRelation link) =>
        db.CanEditArchive(LibraryItemId.From(EntityId.From(link.Primary))) &&
        db.CanEditArchive(LibraryItemId.From(EntityId.From(link.Partner)));

    private static void ProtectRelation(ITransaction tx, IDb db, ModRelation link)
    {
        tx.ProtectArchive(db, LibraryItemId.From(EntityId.From(link.Primary)));
        tx.ProtectArchive(db, LibraryItemId.From(EntityId.From(link.Partner)));
    }

    private static UpdateHistory Receipt(IDb db, IReadOnlyList<ModChoice> completed, DateTimeOffset? retainUntil)
    {
        var changes = completed.Select(VersionChange.FromChoice).ToArray();
        var old = changes.Where(c => c.Sites.Count > 0).Select(c => c.From).ToHashSet();
        var moved = Relations(db).Where(r => old.Contains(r.Primary) || old.Contains(r.Partner)).ToArray();
        if (moved.Any(link => !CanChangeRelation(db, link))) throw new InvalidOperationException(UiText.GameChangesUnavailable);
        return new UpdateHistory(Guid.NewGuid(), DateTimeOffset.UtcNow, db.BasisTxId.Value, changes, retainUntil, moved);
    }

    private static void StageReceipt(ITransaction tx, IDb db, UpdateHistory receipt,
        IEnumerable<ModChoice> reserved, PendingBatch? pending)
    {
        UpdateRecords.RequireUnchanged(tx, db, UpdateRecords.Settings, UpdateRecords.Relations, UpdateRecords.Reserved);
        UpdateRecords.Save(tx, db, receipt.Key, receipt);
        foreach (var change in reserved) Reserve(tx, db, change.File, receipt.RetainUntil!.Value);
        foreach (var link in receipt.MovedLinks)
        {
            ProtectRelation(tx, db, link);
            UpdateRecords.Save(tx, db, link.Key, link.Advance(receipt.Changes));
        }
        if (pending != null)
        {
            UpdateRecords.RequireUnchanged(tx, db, pending.Key);
            UpdateRecords.Remove(tx, db, pending.Key);
        }
    }

    public bool CanUndo(UpdateHistory receipt) => Reverse(connection.Db, receipt, DateTimeOffset.UtcNow) is { Length: > 0 };

    private static LoadoutReplacement[]? Reverse(IDb db, UpdateHistory receipt, DateTimeOffset now)
    {
        if (receipt.Undone != null) return null;
        foreach (var link in receipt.MovedLinks)
        {
            var latest = link.Advance(receipt.Changes);
            if (UpdateRecords.Read<ModRelation>(db, link.Key) == latest &&
                (!CanChangeRelation(db, link) || !CanChangeRelation(db, latest))) return null;
        }
        var changes = new List<LoadoutReplacement>();
        foreach (var file in receipt.Changes.Where(c => c.Sites.Count > 0))
        {
            var old = LibraryItemId.From(EntityId.From(file.From));
            var current = LibraryItemId.From(EntityId.From(file.To));
            if (!db.CanEditArchive(old) || !db.CanEditArchive(current) ||
                !LibraryFile.Load(db, old).IsValid() || !LibraryFile.Load(db, current).IsValid() ||
                Rule(db, current).Pinned) return null;
            if (!HasProvider(db, old))
            {
                var saved = UpdateRecords.Read<StoredVersion>(db, UpdateRecords.ReserveKey(old));
                if (saved == null || saved.Before != receipt.Before || saved.Until <= now) return null;
            }
            var installed = References(db, current);
            var other = References(db, old);
            foreach (var site in file.Sites)
            {
                var found = installed.Where(x => x.Profile.Value.Value == site.Profile &&
                    x.Parent?.Value == site.Parent && !x.Locked).ToArray();
                if (found.Length != 1 || other.Any(x => x.Profile == found[0].Profile && x.Parent == found[0].Parent))
                    return null;
                var match = found[0];
                var group = LoadoutItemGroup.Load(db, match.Group);
                if (!group.UpdateStamp.HasValue || !string.Equals(group.UpdateStamp.Value, receipt.Id.ToString(), StringComparison.Ordinal)) return null;
                changes.Add(new LoadoutReplacement(match.Profile, match.Group, current, old)
                {
                    RestoreGroup = LoadoutItemGroupId.From(EntityId.From(site.Group)),
                });
            }
        }
        return changes.ToArray();
    }

    public async Task UndoAsync(Guid batch, CancellationToken token)
    {
        if (!await _batch.WaitAsync(0, token).ConfigureAwait(false)) throw new InvalidOperationException("Update in progress");
        try
        {
            var db = connection.Db;
            var receipt = UpdateRecords.Read<UpdateHistory>(db, UpdateRecords.History + batch)
                          ?? throw new InvalidOperationException("Missing update record");
            var undo = Reverse(db, receipt, DateTimeOffset.UtcNow);
            if (undo is not { Length: > 0 }) throw new InvalidOperationException("This update cannot be undone");
            var before = connection.AsOf(TxId.From(receipt.Before));
            var options = new ReplacementOptions(RestoreFrom: before, StageRecords: tx =>
            {
                UpdateRecords.RequireUnchanged(tx, db, receipt.Key, UpdateRecords.Reserved, UpdateRecords.Settings, UpdateRecords.Relations);
                foreach (var id in undo.Select(c => c.Replacement).Distinct())
                    if (!HasProvider(db, id)) ReturnArchive(tx, db, id, before);
                foreach (var link in receipt.MovedLinks)
                {
                    // Do not overwrite a relationship the user has since changed or removed.
                    var latest = link.Advance(receipt.Changes);
                    if (UpdateRecords.Read<ModRelation>(db, link.Key) != latest) continue;
                    ProtectRelation(tx, db, link);
                    ProtectRelation(tx, db, latest);
                    UpdateRecords.Save(tx, db, link.Key, link);
                }
                UpdateRecords.Save(tx, db, receipt.Key, receipt with { Undone = DateTimeOffset.UtcNow });
            });
            await services.GetRequiredService<ILoadoutManager>().ReplaceBatch(undo, false, token, db, options).ConfigureAwait(false);
        }
        finally { _batch.Release(); }
    }
}
