using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

public partial class ALoadoutSynchronizer
{
    private bool HasManifest(GameStore store, LocatorId[] ids) =>
        ids.Length != 0 && _fileHashService.GetGameFiles((store, ids)).Any();

    /// <summary>Use the recorded first index as a base if the store has no file list.</summary>
    private Dictionary<GamePath, SyncNodePart> LocalGameFiles(GameInstallMetadata.ReadOnly metadata)
    {
        if (!GameInstallMetadata.InitialDiskStateTransactionId.TryGetValue(metadata, out var scan))
            return [];

        var original = ((ILoadoutSynchronizer)this).GetDiskStateForGameAsOf(metadata, TxId.From(scan.Value));
        var result = new Dictionary<GamePath, SyncNodePart>(original.Count);
        foreach (var (path, part) in original)
            result[path] = FilePart(part.Hash, part.Size);
        foreach (var change in LocalGameChange.FindByGame(metadata.Db, metadata))
        {
            GamePath path = change.Path;
            if (change.Removed) result.Remove(path);
            else result[path] = FilePart(change.Hash, change.Size);
        }
        return result;
    }

    private static SyncNodePart FilePart(Hash hash, Size size) =>
        new() { Hash = hash, Size = size, LastModifiedTicks = 0 };

    private static SyncNode GameFile(SyncNodePart part) =>
        new() { Loadout = part, SourceItemType = LoadoutSourceItemType.Game };

    private void MergeLocalGameFiles(Loadout.ReadOnly loadout, Dictionary<GamePath, SyncNode> tree,
        HashSet<GamePath> deleted)
    {
        var installation = GameInstallMetadata.Load(Connection.Db, loadout.InstallationId);
        if (!installation.IsValid() || HasManifest(installation.Store, loadout.LocatorIds.ToArray())) return;

        foreach (var (path, part) in LocalGameFiles(installation))
        {
            // Explicit removals, mods and generated files have priority over originals.
            if (!deleted.Contains(path)) tree.TryAdd(path, GameFile(part));
        }
    }

    // With no active profile the normal previous tree is empty. A reviewed patch
    // would be mistaken for a new override when a mod next replaces it. Use only
    // an exact match recorded BEFORE this scan, never a newly observed edit.
    private void MergeInactiveBaseline(Loadout.ReadOnly loadout, Dictionary<GamePath, SyncNode> tree)
    {
        var prior = loadout.Installation;
        if (prior.Contains(GameInstallMetadata.LastSyncedLoadout) ||
            !prior.Contains(GameInstallMetadata.InitialDiskStateTransactionId)) return;

        Dictionary<GamePath, GameFileFingerprint>? manifest = null;
        foreach (var entry in LocalGameChange.FindByGame(prior.Db, prior))
        {
            GamePath path = entry.Path;
            if (entry.Removed || entry.Hash == Hash.Zero || path.LocationId != LocationId.Game || IsIgnoredBackupPath(path) ||
                !tree.TryGetValue(path, out var node) || node.SourceItemType != LoadoutSourceItemType.Loadout ||
                !node.HaveLoadout || !node.HaveDisk || node.HavePrevious ||
                node.Disk.Hash != entry.Hash || node.Disk.Size != entry.Size) continue;

            manifest ??= ManifestForReview(prior.Store, loadout.LocatorIds.ToArray());
            if (manifest.Count != 0 && (!manifest.TryGetValue(path, out var current) ||
                                        current.Hash != entry.Hash || current.Size != entry.Size)) continue;

            // Keep the normal backup and pre-write verification rules for replacements.
            node.Previous = node.Disk;
            tree[path] = node;
        }
    }

    /// <summary>
    /// Indexing observes changes made outside NMA2. Capture additions, replacements and removals
    /// only for paths not owned by the profile that was actually applied. Looking at that
    /// transaction rather than today's editor state keeps a disabled mod out of the baseline.
    /// </summary>
    private void RecordLocalChanges(ITransaction tx, GameInstallMetadata.ReadOnly metadata,
        GameInstallation installation, IndexGameResult index)
    {
        if (!metadata.Contains(GameInstallMetadata.InitialDiskStateTransactionId)) return;
        var ids = installation.LocatorResult.LocatorIds.ToArray();
        var hasManifest = HasManifest(installation.LocatorResult.Store, ids);
        if (hasManifest && index.ModifiedFiles.Count == 0) return;

        HashSet<GamePath> owned = [];
        if (GameInstallMetadata.LastSyncedLoadoutTransactionId.TryGetValue(metadata, out var appliedAt) &&
            GameInstallMetadata.LastSyncedLoadoutId.TryGetValue(metadata, out var appliedId))
        {
            var applied = Connection.AsOf(TxId.From(appliedAt.Value));
            var profile = Loadout.Load(applied, appliedId);
            if (!profile.IsValid())
                throw new InvalidDataException("Missing applied profile history");
            var modified = new Dictionary<GamePath, Hash>();
            foreach (var file in WinningFilesQuery(applied, profile))
            {
                var type = ToItemType(file.ItemType);
                if (type == LoadoutSourceItemType.Game) continue;
                var path = new GamePath(file.Location, file.Path);
                owned.Add(path);
                if (type == LoadoutSourceItemType.Loadout && index.ModifiedFiles.TryGetValue(path, out var current) &&
                    current.Hash != file.Hash)
                    modified[path] = current.Hash;
            }
            var configs = IntrinsicFiles(profile);
            owned.UnionWith(configs.Keys);

            // A store patch can replace an active mod at the same path. Ingesting
            // these bytes into the profile and then deleting it would lose the patch.
            if (modified.Count > 0)
            {
                var originals = hasManifest
                    ? _fileHashService.GetGameFiles((installation.LocatorResult.Store, ids))
                        .ToDictionary(item => item.Path, item => FilePart(item.Hash, item.Size))
                    : LocalGameFiles(metadata);
                foreach (var (path, hash) in modified)
                {
                    if (!configs.ContainsKey(path) && originals.TryGetValue(path, out var original) && hash != original.Hash)
                        throw new IOException(UiMessage.Format(UiText.ApplyChangedOriginal, path));
                }
            }
        }

        if (hasManifest) return;
        var changes = LocalGameChange.FindByGame(metadata.Db, metadata)
            .ToDictionary(file => (GamePath)file.Path);
        foreach (var (path, file) in index.NewFiles) Update(path, file.Hash, file.Size, false);
        foreach (var (path, file) in index.ModifiedFiles) Update(path, file.Hash, file.Size, false);
        foreach (var path in index.RemovedFiles) Update(path, Hash.Zero, Size.Zero, true);

        void Update(GamePath path, Hash hash, Size size, bool removed)
        {
            if (owned.Contains(path)) return;
            SetLocalChange(tx, metadata, changes, path, hash, size, removed);
        }
    }

    private static void SetLocalChange(ITransaction tx, GameInstallMetadata.ReadOnly metadata,
        Dictionary<GamePath, LocalGameChange.ReadOnly> changes, GamePath path, Hash hash, Size size, bool removed)
    {
        if (changes.TryGetValue(path, out var entry))
        {
            tx.Add(entry.Id, LocalGameChange.Hash, hash);
            tx.Add(entry.Id, LocalGameChange.Size, size);
            tx.Add(entry.Id, LocalGameChange.Removed, removed);
        }
        else
        {
            _ = new LocalGameChange.New(tx)
            {
                GameId = metadata.Id,
                Path = path.ToGamePathParentTuple(metadata.Id),
                Hash = hash,
                Size = size,
                Removed = removed,
            };
        }
    }
}
