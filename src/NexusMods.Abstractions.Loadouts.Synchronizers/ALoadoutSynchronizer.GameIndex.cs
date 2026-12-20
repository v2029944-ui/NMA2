using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

public partial class ALoadoutSynchronizer
{
    /// <summary>Read the game root and the already available store data without starting an update or writing an index.</summary>
    public async Task<GameIndexPreview> PreviewGameIndexAsync(LoadoutId profileId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var lease = await _lock.LockAsync(token).ConfigureAwait(false);
        return await ReadGameIndexAsync(profileId, token).ConfigureAwait(false);
    }

    /// <summary>After store repair, repeat the full check before committing only the reviewed index.</summary>
    public async Task ConfirmGameIndexAsync(GameIndexPreview approval, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(approval);
        token.ThrowIfCancellationRequested();
        using var lease = await _lock.LockAsync(token).ConfigureAwait(false);
        var profile = CurrentProfile(approval.Snapshot.Profile);
        using var guard = new ApplyFiles(profile.InstallationInstance, Logger);
        var current = await ReadGameIndexAsync(approval.Snapshot.Profile, token).ConfigureAwait(false);
        approval.Verify(current);
        using var tx = Connection.BeginTransaction();
        StoreVerifiedGameIndex(profile, current, tx);
        token.ThrowIfCancellationRequested();
        VerifySource(profile, current);
        await tx.Commit().ConfigureAwait(false);
    }

    private Loadout.ReadOnly CurrentProfile(LoadoutId id)
    {
        var profile = Loadout.Load(Connection.Db, id);
        if (!profile.IsValid()) throw new IOException(UiText.GameReviewIndexStale);
        if (!_gameRegistry.TryGetGameInstallation(profile, out _)) throw new IOException(UiText.GameReviewIndexMoved);
        return profile;
    }

    private static GameLocatorResult LocateForReview(Loadout.ReadOnly profile)
    {
        var game = profile.InstallationInstance;
        var known = game.LocatorResult;
        if (!string.Equals(game.Locations[LocationId.Game].Path.ToString(), profile.Installation.Path,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException(UiText.GameReviewIndexMoved);

        bool Matches(GameLocatorResult candidate) => candidate.Game.GameId == game.Game.GameId &&
            candidate.Store == profile.Installation.Store && candidate.Path == known.Path;

        if (known.Locator.TryLocate(game.Game, out var fresh) && Matches(fresh)) return fresh;
        return known.Locator.Locate().FirstOrDefault(Matches) ?? throw new IOException(UiText.GameReviewIndexMoved);
    }

    private static LocatorId[] OrderedIds(IEnumerable<LocatorId> ids) =>
        ids.Distinct().OrderBy(id => id.Value, StringComparer.OrdinalIgnoreCase).ToArray();

    private void VerifySource(Loadout.ReadOnly profile, GameIndexPreview current)
    {
        var location = LocateForReview(profile);
        if (!ReferenceEquals(Connection.Db, current.Snapshot.Basis) ||
            !ReferenceEquals(_fileHashService.Current, current.Snapshot.Hashes) ||
            !string.Equals(location.StoreIdentifier, current.Snapshot.StoreId, StringComparison.Ordinal) ||
            !current.DetectedIds.SequenceEqual(OrderedIds(location.LocatorIds)))
            throw new IOException(UiText.GameReviewIndexStale);
    }

    private async Task<GameIndexPreview> ReadGameIndexAsync(LoadoutId profileId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var profile = CurrentProfile(profileId);
        var game = profile.InstallationInstance;
        ApplyFiles.ThrowIfInterrupted(game);
        var location = LocateForReview(profile);
        var hashes = _fileHashService.Current;
        var ids = OrderedIds(location.LocatorIds);
        var version = ids.Length > 0 && _fileHashService.TryGetVanityVersion((location.Store, ids), out var known)
            ? known : VanityVersion.DefaultValue;
        var metadata = profile.Installation;
        var source = new GameIndexPreview.Source(profileId, profile.Db, hashes, metadata.Path, location.StoreIdentifier,
            location.Store, profile.GameVersion, version, metadata.Contains(GameInstallMetadata.LastSyncedLoadout));
        var manifest = ManifestForReview(location.Store, ids);
        var scanned = await GameIndexScanner.ReadAsync(game, GamePathFilter, token).ConfigureAwait(false);
        var rows = DescribeGameIndex(metadata, manifest, scanned, token);
        var preview = new GameIndexPreview(source, OrderedIds(profile.LocatorIds), ids, rows);
        ApplyFiles.ThrowIfInterrupted(game);
        VerifySource(profile, preview);
        return preview;
    }

    private Dictionary<GamePath, GameFileFingerprint> ManifestForReview(GameStore store, LocatorId[] ids)
    {
        var files = new Dictionary<GamePath, GameFileFingerprint>();
        if (ids.Length == 0 || store == GameStore.ManuallyAdded || store == GameStore.Unknown) return files;
        foreach (var file in _fileHashService.GetGameFiles((store, ids)))
        {
            if (file.Path.LocationId != LocationId.Game || GamePathFilter.ShouldFilter(file.Path)) continue;
            var expected = new GameFileFingerprint(file.Hash, file.Size);
            if (file.Hash == Hash.Zero || (!files.TryAdd(file.Path, expected) && files[file.Path] != expected))
                throw new IOException(UiText.GameReviewIndexAmbiguous);
        }
        return files;
    }

    private HashSet<GamePath> AppliedPaths(GameInstallMetadata.ReadOnly metadata)
    {
        if (AppliedProfile(metadata) is not { } applied) return [];
        var paths = IntrinsicFiles(applied).Keys.ToHashSet();
        foreach (var file in WinningFilesQuery(applied.Db, applied))
            if (ToItemType(file.ItemType) != LoadoutSourceItemType.Game)
                paths.Add(new GamePath(file.Location, file.Path));
        return paths;
    }

    private GameIndexEntry[] DescribeGameIndex(GameInstallMetadata.ReadOnly metadata,
        Dictionary<GamePath, GameFileFingerprint> manifest, Dictionary<GamePath, IndexFileResult> scanned, CancellationToken token)
    {
        var owned = AppliedPaths(metadata);
        var local = LocalGameFiles(metadata);
        var previous = GetDiskState(metadata);
        var paths = previous.Keys.Concat(local.Keys).Concat(scanned.Keys).Concat(manifest.Keys)
            .Where(path => path.LocationId == LocationId.Game && !GamePathFilter.ShouldFilter(path)).Distinct();
        var rows = new List<GameIndexEntry>();
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            GameFileFingerprint? indexed = previous.TryGetValue(path, out var old) ? new(old.Hash, old.Size) : null;
            GameFileFingerprint? actual = scanned.TryGetValue(path, out var file) ? new(file.Hash, file.Size) : null;
            GameFileFingerprint? expected = manifest.TryGetValue(path, out var wanted) ? wanted : null;
            var managed = owned.Contains(path);
            var origin = GameIndexOrigin.Unknown;
            if (!managed && actual is { } current)
            {
                if (expected == current) origin = GameIndexOrigin.Manifest;
                else if (expected == null && local.TryGetValue(path, out var original) &&
                         current == new GameFileFingerprint(original.Hash, original.Size)) origin = GameIndexOrigin.Local;
            }
            rows.Add(new GameIndexEntry(path, indexed, actual, expected, origin, managed, actual == null ? null : file.LastModified));
        }
        return rows.OrderBy(row => row.Change == GameIndexChange.Unchanged)
            .ThenBy(row => row.Origin).ThenBy(row => row.Path.Path.ToString(), StringComparer.Ordinal).ToArray();
    }

    private void StoreVerifiedGameIndex(Loadout.ReadOnly profile, GameIndexPreview current, ITransaction tx)
    {
        var metadata = profile.Installation;
        var previous = GetDiskState(metadata);
        var local = LocalGameFiles(metadata);
        var changes = LocalGameChange.FindByGame(profile.Db, metadata).ToDictionary(item => (GamePath)item.Path);
        foreach (var row in current.Files)
        {
            if (row.Actual is not { } actual || actual != row.Expected || row.Modified is not { } modified)
                throw new InvalidOperationException(UiText.GameReviewIndexBlocked);
            if (previous.TryGetValue(row.Path, out var old))
            {
                if (old.Hash != actual.Hash) tx.Add(old.Id, DiskStateEntry.Hash, actual.Hash);
                if (old.Size != actual.Size) tx.Add(old.Id, DiskStateEntry.Size, actual.Size);
                if (old.LastModified != modified) tx.Add(old.Id, DiskStateEntry.LastModified, modified);
            }
            else
            {
                _ = new DiskStateEntry.New(tx, tx.TempId(DiskStateEntry.EntryPartition))
                {
                    GameId = metadata.Id,
                    Path = row.Path.ToGamePathParentTuple(metadata.Id),
                    Hash = actual.Hash,
                    Size = actual.Size,
                    LastModified = modified,
                };
            }
            // Keep the recovery baseline available if a later database no longer lists this build.
            // The overlay carries local evidence only. A future review must re-read the manifest.
            if (!local.TryGetValue(row.Path, out var basis) || basis.Hash != actual.Hash || basis.Size != actual.Size)
                SetLocalChange(tx, metadata, changes, row.Path, actual.Hash, actual.Size, false);
        }

        foreach (var id in current.RecordedIds.Except(current.DetectedIds)) tx.Retract(profile, Loadout.LocatorIds, id);
        foreach (var id in current.DetectedIds.Except(current.RecordedIds)) tx.Add(profile, Loadout.LocatorIds, id);
        if (profile.GameVersion != current.DetectedVersion) tx.Add(profile, Loadout.GameVersion, current.DetectedVersion);
        tx.Add(metadata, GameInstallMetadata.LastScannedDiskStateTransactionId, EntityId.From(TxId.Tmp.Value));
    }
}
