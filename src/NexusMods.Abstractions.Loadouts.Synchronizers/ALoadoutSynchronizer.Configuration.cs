using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Localization;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Abstractions.Loadouts.Synchronizers.Rules;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

public partial class ALoadoutSynchronizer
{
    private const int MaximumConfigBytes = 16 * 1024 * 1024;

    private Loadout.ReadOnly? AppliedProfile(GameInstallMetadata.ReadOnly game)
    {
        if (!GameInstallMetadata.LastSyncedLoadoutTransactionId.TryGetValue(game, out var when) ||
            !GameInstallMetadata.LastSyncedLoadoutId.TryGetValue(game, out var id)) return null;
        var profile = Loadout.Load(Connection.AsOf(TxId.From(when.Value)), id);
        return profile.IsValid() ? profile : null;
    }

    // A change in priority can affect plugin order even when the file hashes match.
    private bool OrderChanged(Loadout.ReadOnly loadout)
    {
        if (IntrinsicFiles(loadout).Count == 0 || AppliedProfile(loadout.Installation) is not { } applied) return false;
        static IEnumerable<(EntityId Target, ulong Priority)> Order(Loadout.ReadOnly profile) =>
            LoadoutItemGroupPriority.FindByLoadout(profile.Db, profile)
                .OrderBy(p => p.Priority).ThenBy(p => p.TargetId.Value).Select(p => (p.TargetId.Value, p.Priority.Value));
        return applied.Id != loadout.Id || !Order(applied).SequenceEqual(Order(loadout));
    }

    public async Task<PluginOrderPreview?> PreviewPluginOrderAsync(Loadout.ReadOnly profile)
    {
        if (!IntrinsicFiles(profile).Values.OfType<IPluginOrderSource>().Any()) return null;
        var tree = await BuildSyncTree(profile).ConfigureAwait(false);
        ProcessSyncTree(tree);
        PluginOrderPreview? preview = null;
        await PrepareConfigurations(profile, tree, tx: null, present: order => preview = order).ConfigureAwait(false);
        return preview ?? throw new IOException(UiMessage.Format(UiText.ConfigChanged, "plugins.txt"));
    }

    private async Task<Dictionary<GamePath, byte[]>> PrepareConfigurations(
        Loadout.ReadOnly profile, Dictionary<GamePath, SyncNode> tree, ITransaction? tx,
        PluginOrderPreview? approved = null, Action<PluginOrderPreview>? present = null)
    {
        var results = new Dictionary<GamePath, byte[]>();
        var generators = IntrinsicFiles(profile);
        if (generators.Count == 0)
        {
            approved?.Verify(null);
            return results;
        }

        var previous = new Dictionary<GamePath, Hash>();
        var lastProfile = AppliedProfile(profile.Installation);
        if (lastProfile is { } applied)
        {
            foreach (var file in WinningFilesQuery(applied.Db, applied))
                if (ToItemType(file.ItemType) == LoadoutSourceItemType.Loadout)
                    previous[new GamePath(file.Location, file.Path)] = file.Hash;
        }

        foreach (var (path, generator) in generators)
        {
            if (!tree.TryGetValue(path, out var node) || node.SourceItemType != LoadoutSourceItemType.Intrinsic) continue;
            var target = profile.InstallationInstance.Locations.ToAbsolutePath(path);
            var before = await ReadConfiguration(target, node);
            byte[]? bytes;
            if ((approved != null || present != null) && generator is IPluginOrderSource source)
            {
                var description = await source.DescribeAsync(profile, tree, previous, before).ConfigureAwait(false);
                bytes = description.Content;
                var order = new PluginOrderPreview(profile.LoadoutId, path, before, bytes, description.Positions);
                approved?.Verify(order);
                approved = null;
                present?.Invoke(order);
            }
            else
            {
                bytes = await generator.RenderAsync(profile, tree, previous, before).ConfigureAwait(false);
            }
            if (tx != null && lastProfile is { } last && node.Previous.Hash != node.Disk.Hash)
            {
                // Separate edits made by the game or user from the old profile's own lines.
                // A later deactivation must restore the edited settings, not the first scan.
                var clean = before == null ? null :
                    await generator.RenderAsync(last, new Dictionary<GamePath, SyncNode>(), previous, before) ?? before;
                await RecordSettingsChange(tx, profile.Installation, path, clean);
            }
            node.Actions = Actions.DoNothing;
            if (bytes != null && (before == null || !bytes.AsSpan().SequenceEqual(before)))
            {
                if (bytes.Length > MaximumConfigBytes) throw new InvalidDataException(string.Format(UiText.ConfigTooLarge, path));
                results.Add(path, bytes);
                node.Actions = node.HaveDisk ? Actions.BackupFile | Actions.WriteIntrinsic : Actions.WriteIntrinsic;
            }
            tree[path] = node;
        }
        approved?.Verify(null);
        return results;
    }

    private async Task RecordSettingsChange(ITransaction tx, GameInstallMetadata.ReadOnly metadata, GamePath path, byte[]? clean)
    {
        var changes = LocalGameChange.FindByGame(metadata.Db, metadata).ToDictionary(entry => (GamePath)entry.Path);
        if (clean == null)
        {
            SetLocalChange(tx, metadata, changes, path, Hash.Zero, Size.Zero, true);
            return;
        }

        var hash = Xx3Hasher.Hash(clean);
        var size = Size.FromLong(clean.LongLength);
        if (!await _fileStore.HaveFile(hash))
        {
            using var source = new MemoryStreamFactory(path.FileName, new MemoryStream(clean, writable: false));
            await _fileStore.BackupFiles([new ArchivedFileEntry(source, hash, size)], deduplicate: false);
        }
        if (!GameBackedUpFile.FindByGameInstall(metadata.Db, metadata).Any(entry => entry.Hash == hash))
            _ = new GameBackedUpFile.New(tx) { GameInstallId = metadata, Hash = hash };
        SetLocalChange(tx, metadata, changes, path, hash, size, false);
    }

    private static async Task<byte[]?> ReadConfiguration(AbsolutePath path, SyncNode node)
    {
        if (!node.HaveDisk && !path.FileExists) return null;
        if (node.HaveDisk && path.FileExists)
        {
            await using var stream = path.Read();
            if (stream.Length > MaximumConfigBytes) throw new InvalidDataException(string.Format(UiText.ConfigTooLarge, path.FileName));
            var bytes = new byte[checked((int)stream.Length)];
            await stream.ReadExactlyAsync(bytes);
            if (Xx3Hasher.Hash(bytes) == node.Disk.Hash) return bytes;
        }
        throw new IOException(string.Format(UiText.ConfigChanged, path.FileName));
    }

    private static void RecordConfigurations(Dictionary<GamePath, byte[]> generated,
        Dictionary<GamePath, SyncNode> tree, GameLocations locations, ITransaction tx, EntityId installation)
    {
        foreach (var (path, bytes) in generated)
        {
            var node = tree[path];
            var destination = locations.ToAbsolutePath(path);
            var hash = Xx3Hasher.Hash(bytes);
            var size = Size.FromLong(bytes.LongLength);
            var modified = new DateTimeOffset(destination.FileInfo.LastWriteTimeUtc);
            if (node.HaveDisk)
            {
                tx.Add(node.Disk.EntityId, DiskStateEntry.Hash, hash);
                tx.Add(node.Disk.EntityId, DiskStateEntry.Size, size);
                tx.Add(node.Disk.EntityId, DiskStateEntry.LastModified, modified);
            }
            else
            {
                _ = new DiskStateEntry.New(tx, tx.TempId(DiskStateEntry.EntryPartition))
                {
                    GameId = installation,
                    Path = path.ToGamePathParentTuple(installation),
                    Hash = hash,
                    Size = size,
                    LastModified = modified,
                };
            }
        }
    }

    private void RestoreOriginalConfigurations(GameInstallMetadata.ReadOnly game, Dictionary<GamePath, SyncNode> desired)
    {
        if (AppliedProfile(game) is not { } applied) return;
        var configs = IntrinsicFiles(applied);
        if (configs.Count == 0) return;
        // A store manifest describes the game folder only. Preserve the original
        // settings from the user's profile even for an installation with a manifest.
        var original = LocalGameFiles(game);
        foreach (var path in configs.Keys)
            if (original.TryGetValue(path, out var part))
                desired[path] = GameFile(part);
    }
}
