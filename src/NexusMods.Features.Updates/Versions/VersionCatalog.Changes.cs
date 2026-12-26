using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

internal sealed partial class VersionCatalog
{
    /// <summary>Remove only the confirmed older versions, never uninstall or edit a profile.</summary>
    public Task<int> RemoveOldAsync(IReadOnlyCollection<ModChoice> confirmed, CancellationToken token) =>
        RemoveOldAsync(confirmed, reviewed: null, token);

    private async Task<int> RemoveOldAsync(IReadOnlyCollection<ModChoice> confirmed, IDb? reviewed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var db = reviewed ?? connection.Db;
        foreach (var choice in confirmed)
        {
            db.RequireWritableArchive(choice.File.Id);
            if (choice.Next is { } next) db.RequireWritableArchive(next.Id);
        }
        var (removal, linked) = await FindRemovableAsync(db, confirmed, token).ConfigureAwait(false);
        if (reviewed != null && removal.Count != confirmed.Count) throw new SelectionChangedException();
        if (removal.Count == 0) return 0;
        using var tx = connection.BeginTransaction();
        tx.Add(new RequireUnused(removal, linked, reviewed, token));
        UpdateRecords.RequireUnchanged(tx, db, UpdateRecords.Settings, UpdateRecords.Reserved);
        foreach (var id in removal.Keys)
        {
            tx.Delete(id.Value, recursive: true);
            UpdateRecords.Remove(tx, db, UpdateRecords.FileKey(id));
        }
        token.ThrowIfCancellationRequested();
        var result = await tx.Commit().ConfigureAwait(false);
        var removed = removal.Keys.Count(id => !LibraryItem.Load(result.Db, id).IsValid());
        foreach (var id in removal.Keys) _cache.TryRemove(id.Value, out _);
        if (removed != 0)
        {
            // Deduplicated blocks may belong to several archives or a game baseline.
            // Only the existing garbage collector can decide which blocks can be reclaimed.
            try { await services.GetRequiredService<IGarbageCollectorRunner>().RunAsync().ConfigureAwait(false); }
            catch (Exception e) when (IsCleanupFailure(e))
            {
                LogReclamationDeferred(services.GetRequiredService<ILogger<VersionCatalog>>(), e);
            }
        }
        return removed;
    }

    // Keep the generated callbacks in one syntax tree so input file order cannot
    // change the order of their static initializers in the release assembly.
    [LoggerMessage(Level = LogLevel.Warning, Message = "Profiles updated. Old library entries retained after a cleanup error")]
    private static partial void LogCleanupFailure(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Version entries removed, storage reclamation deferred")]
    private static partial void LogReclamationDeferred(ILogger logger, Exception error);

    private static bool IsCleanupFailure(Exception e) => e is IOException or UnauthorizedAccessException or
        InvalidDataException or InvalidOperationException or OperationCanceledException or KeyNotFoundException or TimeoutException;

    private async Task<(Dictionary<LibraryItemId, LibraryItemId> Removal, Dictionary<LibraryItemId, EntityId> Linked)>
        FindRemovableAsync(IDb db, IReadOnlyCollection<ModChoice> confirmed, CancellationToken token)
    {
        var missing = UnavailableItems(db, token);
        var removal = new Dictionary<LibraryItemId, LibraryItemId>();
        var linked = new Dictionary<LibraryItemId, EntityId>();
        foreach (var choice in confirmed)
        {
            if (choice.File.Pinned || choice.Next is not { } keep || keep.Id == choice.File.Id) continue;
            if (missing.Contains(choice.File.Id.Value) || missing.Contains(keep.Id.Value)) continue;
            var oldFile = LibraryFile.Load(db, choice.File.Id);
            var keepFile = LibraryFile.Load(db, keep.Id);
            if (!oldFile.IsValid() || !keepFile.IsValid()) continue;
            var current = RecheckLink(db, await DescribeAsync(db, oldFile, token).ConfigureAwait(false), choice.File);
            var newer = RecheckLink(db, await DescribeAsync(db, keepFile, token).ConfigureAwait(false), keep);
            if (current.Pinned || !current.Unused || !HasProvider(db, current.Id) || !HasProvider(db, newer.Id)) continue;

            // The last link to an unassigned archive disappeared during replacement.
            // Recover its game only when the confirmed successor now occupies that slot.
            if (current.TargetGame == null && choice.File.TargetGame is { } game &&
                choice.File.Uses.Any(before => newer.Uses.Any(after => after.Profile == before.Profile && after.Parent == before.Parent)))
                current = current with { TargetGame = game };
            if (!newer.IsUpgradeOf(current)) continue;
            if (!removal.TryAdd(current.Id, newer.Id)) continue;
            if (newer.MetadataId is { } successor) linked[newer.Id] = successor;
            if (current.Linked != null && current.MetadataId is { } reference) linked[current.Id] = reference;
        }
        // A stale selection must never delete the file another requested removal relies on.
        foreach (var id in removal.Values.ToArray()) removal.Remove(id);
        return (removal, linked);
    }

    // Validate against the database revision actually being committed, including hidden snapshots.
    private sealed class RequireUnused(Dictionary<LibraryItemId, LibraryItemId> removal,
        Dictionary<LibraryItemId, EntityId> linked, IDb? reviewed, CancellationToken token) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            token.ThrowIfCancellationRequested();
            // A new release may supersede the confirmed target while both existing
            // archives are still valid. Compare the revision as part of the transaction.
            if (reviewed != null && basis.BasisTxId != reviewed.BasisTxId)
                throw new SelectionChangedException();
            foreach (var (id, keep) in removal)
            {
                basis.RequireWritableArchive(id);
                basis.RequireWritableArchive(keep);
                var file = LibraryFile.Load(basis, id);
                if (!file.IsValid() || !LibraryFile.Load(basis, keep).IsValid() || Rule(basis, id).Pinned ||
                    !HasProvider(basis, id) || !HasProvider(basis, keep) ||
                    LibraryLinkedLoadoutItem.FindByLibraryItem(basis, id).Count > 0 || InCollection(basis, file))
                    throw new InvalidOperationException("The archive is no longer eligible for cleanup");
                if (linked.TryGetValue(keep, out var successor))
                {
                    var retained = NexusModsFileMetadata.Load(basis, successor);
                    if (!retained.IsValid() || retained.Unavailable == true) throw new SelectionChangedException();
                }
                if (!linked.TryGetValue(id, out var metadata)) continue;
                var remote = NexusModsFileMetadata.Load(basis, metadata);
                if (!remote.IsValid() || CollectionDownloadNexusMods.FindByFileUid(basis, remote.Uid).Count > 0)
                    throw new InvalidOperationException("A collection now requires this file");
            }
        }
    }
}
