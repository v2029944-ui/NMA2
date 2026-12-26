using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Library;

namespace NexusMods.Features.Updates;

internal sealed partial class VersionCatalog
{
    // The file-store GC already retains the entries of every LibraryArchive. Withdraw its
    // provider membership, not its contents. This avoids duplicating several GiB per update.
    private static void Reserve(ITransaction tx, IDb db, ModRelease old, DateTimeOffset until)
    {
        var id = old.Id;
        tx.ProtectArchive(db, id);
        var local = LocalFile.Load(db, id);
        var nexus = NexusModsLibraryItem.Load(db, id);
        if (!local.IsValid() && !nexus.IsValid()) throw new InvalidOperationException("Missing archive provider");
        if (local.IsValid()) tx.Retract(id, LocalFile.OriginalPath, local.OriginalPath);
        var download = DownloadedFile.Load(db, id);
        if (download.IsValid()) tx.Retract(id, DownloadedFile.DownloadPageUri, download.DownloadPageUri);
        if (nexus.IsValid())
        {
            tx.Retract(id, NexusModsLibraryItem.FileMetadataId, nexus.FileMetadata.Id);
            tx.Retract(id, NexusModsLibraryItem.ModPageMetadataId, nexus.ModPageMetadata.Id);
        }
        tx.Add(new RequireReleasable(old.Id, old.MetadataId, allowExistingLinks: true));
        UpdateRecords.Save(tx, db, UpdateRecords.ReserveKey(id),
            new StoredVersion(old.Key, db.BasisTxId.Value, until, old.MetadataId?.Value));
    }

    private static void ReturnArchive(ITransaction tx, IDb db, LibraryItemId id, IDb previous)
    {
        previous.RequireWritableArchive(id);
        tx.ProtectArchive(db, id);
        var local = LocalFile.Load(previous, id);
        var nexus = NexusModsLibraryItem.Load(previous, id);
        if (!local.IsValid() && !nexus.IsValid()) throw new InvalidOperationException("Invalid reserve");
        if (local.IsValid()) tx.Add(id, LocalFile.OriginalPath, local.OriginalPath);
        var download = DownloadedFile.Load(previous, id);
        if (download.IsValid()) tx.Add(id, DownloadedFile.DownloadPageUri, download.DownloadPageUri);
        if (nexus.IsValid())
        {
            if (!NexusModsFileMetadata.Load(db, nexus.FileMetadata.Id).IsValid() ||
                !NexusModsModPageMetadata.Load(db, nexus.ModPageMetadata.Id).IsValid())
                throw new InvalidOperationException("Archived file metadata is unavailable");
            tx.Add(id, NexusModsLibraryItem.FileMetadataId, nexus.FileMetadata.Id);
            tx.Add(id, NexusModsLibraryItem.ModPageMetadataId, nexus.ModPageMetadata.Id);
        }
        UpdateRecords.Remove(tx, db, UpdateRecords.ReserveKey(id));
    }

    public async Task<int> PurgeExpiredAsync(DateTimeOffset now, CancellationToken token)
    {
        if (!await _batch.WaitAsync(0, token).ConfigureAwait(false)) return 0;
        try
        {
            var db = connection.Db;
            var expired = UpdateRecords.All<StoredVersion>(db, UpdateRecords.Reserved)
                .Where(entry => entry.Until <= now).ToArray();
            if (expired.Length == 0) return 0;
            using var tx = connection.BeginTransaction();
            UpdateRecords.RequireUnchanged(tx, db, UpdateRecords.Reserved, UpdateRecords.Settings);
            var removed = 0;
            var processed = new List<EntityId>();
            foreach (var entry in expired)
            {
                token.ThrowIfCancellationRequested();
                var id = LibraryItemId.From(EntityId.From(entry.File));
                var original = connection.AsOf(TxId.From(entry.Before));
                if (!db.CanEditArchive(id) || !original.CanEditArchive(id)) continue;
                tx.ProtectArchive(db, id);
                processed.Add(id.Value);
                var file = LibraryFile.Load(db, id);
                EntityId? metadata = entry.Metadata.HasValue ? EntityId.From(entry.Metadata.Value) : null;
                if (file.IsValid() && !HasProvider(db, id))
                {
                    if (LibraryLinkedLoadoutItem.FindByLibraryItem(db, id).Count > 0 || NeedsArchive(db, file, metadata))
                    {
                        ReturnArchive(tx, db, id, original);
                        continue;
                    }
                    tx.Add(new RequireReleasable(id, metadata, allowExistingLinks: false));
                    tx.Delete(id.Value, recursive: true);
                    UpdateRecords.Remove(tx, db, UpdateRecords.FileKey(id));
                    removed++;
                }
                UpdateRecords.Remove(tx, db, UpdateRecords.ReserveKey(id));
            }
            token.ThrowIfCancellationRequested();
            if (processed.Count == 0) return 0;
            await tx.Commit().ConfigureAwait(false);
            foreach (var file in processed) _cache.TryRemove(file, out _);
            if (removed > 0) await services.GetRequiredService<IGarbageCollectorRunner>().RunAsync().ConfigureAwait(false);
            return removed;
        }
        finally { _batch.Release(); }
    }

    private static bool HasProvider(IDb db, LibraryItemId id) =>
        LocalFile.Load(db, id).IsValid() || NexusModsLibraryItem.Load(db, id).IsValid();

    private static bool NeedsArchive(IDb db, LibraryFile.ReadOnly file, EntityId? metadata)
    {
        if (InCollection(db, file) || Rule(db, file.AsLibraryItem().LibraryItemId).Pinned) return true;
        if (metadata is not { } id) return false;
        var remote = NexusModsFileMetadata.Load(db, id);
        return !remote.IsValid() || CollectionDownloadNexusMods.FindByFileUid(db, remote.Uid).Count > 0;
    }

    private sealed class RequireReleasable(LibraryItemId id, EntityId? metadata, bool allowExistingLinks) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);
        public void Apply(ITransaction tx, IDb basis)
        {
            var file = LibraryFile.Load(basis, id);
            if (!file.IsValid() || NeedsArchive(basis, file, metadata) ||
                !allowExistingLinks && (HasProvider(basis, id) || LibraryLinkedLoadoutItem.FindByLibraryItem(basis, id).Count > 0))
                throw new InvalidOperationException("Archive is now in use");
        }
    }
}
