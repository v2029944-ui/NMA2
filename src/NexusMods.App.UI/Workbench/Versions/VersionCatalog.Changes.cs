using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.App.UI.Workbench;

internal sealed partial class VersionCatalog
{
    /// <summary>Remove only the confirmed older versions, never uninstall or edit a profile.</summary>
    public async Task<int> RemoveOldAsync(IReadOnlyCollection<ModChoice> confirmed, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var db = _conn.Db;
        var removal = new Dictionary<LibraryItemId, LibraryItemId>();
        var linked = new Dictionary<LibraryItemId, EntityId>();
        foreach (var choice in confirmed)
        {
            if (choice.File.Pinned || choice.Next is not { } keep || keep.Id == choice.File.Id) continue;
            var oldFile = LibraryFile.Load(db, choice.File.Id);
            var keepFile = LibraryFile.Load(db, keep.Id);
            if (!oldFile.IsValid() || !keepFile.IsValid()) continue;
            var current = RecheckLink(db, await Describe(db, oldFile, token), choice.File);
            var newer = RecheckLink(db, await Describe(db, keepFile, token), keep);
            if (current.Pinned || !current.Unused || !HasProvider(db, current.Id) || !HasProvider(db, newer.Id)) continue;

            // The last link to an unassigned archive disappeared during replacement.
            // Recover its game only when the confirmed successor now occupies that slot.
            if (current.TargetGame == null && choice.File.TargetGame is { } game &&
                choice.File.Uses.Any(before => newer.Uses.Any(after => after.Profile == before.Profile && after.Parent == before.Parent)))
                current = current with { TargetGame = game };
            if (!newer.IsUpgradeOf(current)) continue;
            removal.TryAdd(current.Id, newer.Id);
            if (current.Linked != null && current.MetadataId is { } reference) linked[current.Id] = reference;
        }
        // A stale selection must never delete the file another requested removal relies on.
        foreach (var id in removal.Values.ToArray()) removal.Remove(id);
        if (removal.Count == 0) return 0;
        using var tx = _conn.BeginTransaction();
        tx.Add(new RequireUnused(removal, linked));
        UpdateRecords.RequireUnchanged(tx, db, UpdateRecords.Settings, UpdateRecords.Reserved);
        foreach (var id in removal.Keys)
        {
            tx.Delete(id.Value, recursive: true);
            UpdateRecords.Remove(tx, db, UpdateRecords.FileKey(id));
        }
        token.ThrowIfCancellationRequested();
        var result = await tx.Commit();
        var removed = removal.Keys.Count(id => !LibraryItem.Load(result.Db, id).IsValid());
        foreach (var id in removal.Keys) _cache.TryRemove(id.Value, out _);
        if (removed != 0)
        {
            // Deduplicated blocks may belong to several archives or a game baseline.
            // Only the existing garbage collector can decide which blocks can be reclaimed.
            try { await services.GetRequiredService<IGarbageCollectorRunner>().RunAsync(); }
            catch (Exception e)
            {
                services.GetRequiredService<ILogger<VersionCatalog>>().LogWarning(e,
                    "Version entries removed, storage reclamation deferred");
            }
        }
        return removed;
    }

    // Validate against the database revision actually being committed, including hidden snapshots.
    private sealed class RequireUnused(Dictionary<LibraryItemId, LibraryItemId> removal,
        Dictionary<LibraryItemId, EntityId> linked) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            foreach (var (id, keep) in removal)
            {
                var file = LibraryFile.Load(basis, id);
                if (!file.IsValid() || !LibraryFile.Load(basis, keep).IsValid() || Rule(basis, id).Pinned ||
                    !HasProvider(basis, id) || !HasProvider(basis, keep) ||
                    LibraryLinkedLoadoutItem.FindByLibraryItem(basis, id).Any() || InCollection(basis, file))
                    throw new InvalidOperationException("The archive is no longer eligible for cleanup");
                if (!linked.TryGetValue(id, out var metadata)) continue;
                var remote = NexusModsFileMetadata.Load(basis, metadata);
                if (!remote.IsValid() || CollectionDownloadNexusMods.FindByFileUid(basis, remote.Uid).Any())
                    throw new InvalidOperationException("A collection now requires this file");
            }
        }
    }
}
