using NexusMods.Sdk.Localization;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CommunityToolkit.HighPerformance.Buffers;
using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Loadouts.Files.Diff;
using NexusMods.Abstractions.Loadouts.Sorting;
using NexusMods.Abstractions.Loadouts.Synchronizers.Rules;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.IndexSegments;
using NexusMods.MnemonicDB.Abstractions.Query;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Loadouts;
using Reloaded.Memory.Extensions;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;


/// <summary>
/// Base class for loadout synchronizers, provides some common functionality. Does not have to be user,
/// but reduces a lot of boilerplate, and is highly recommended.
/// </summary>
public partial class ALoadoutSynchronizer : ILoadoutSynchronizer
{
    /// <summary>
    /// Bound the total size of new backups in one operation.
    /// </summary>
    private static Size MaximumBackupSize => Size.GB * 5;

    private readonly ScopedAsyncLock _lock = new();
    private readonly IFileStore _fileStore;

    protected readonly ILogger Logger;
    private readonly IOSInformation _os;
    private readonly ISorter _sorter;
    private readonly IGarbageCollectorRunner _garbageCollectorRunner;
    private readonly ISynchronizerService _synchronizerService;
    private readonly IServiceProvider _serviceProvider;
    private readonly ILoadoutManager _loadoutManager;
    private readonly IGameLocationsService _gameLocationsService;
    private readonly IGameRegistry _gameRegistry;

    private readonly StringPool _fileNamePool = new();

    /// <summary>
    /// Connection.
    /// </summary>
    protected readonly IConnection Connection;

    private readonly IJobMonitor _jobMonitor;
    private readonly IFileHashesService _fileHashService;

    /// <summary>
    /// Loadout synchronizer base constructor.
    /// </summary>
    protected ALoadoutSynchronizer(
        IServiceProvider serviceProvider,
        ILogger logger,
        IFileStore fileStore,
        ISorter sorter,
        IConnection conn,
        IOSInformation os,
        IFileHashesService fileHashService,
        IGarbageCollectorRunner garbageCollectorRunner)
    {
        _serviceProvider = serviceProvider;
        _synchronizerService = serviceProvider.GetRequiredService<ISynchronizerService>();
        _jobMonitor = serviceProvider.GetRequiredService<IJobMonitor>();
        _loadoutManager = serviceProvider.GetRequiredService<ILoadoutManager>();
        _gameLocationsService = serviceProvider.GetRequiredService<IGameLocationsService>();
        _gameRegistry = serviceProvider.GetRequiredService<IGameRegistry>();

        _fileHashService = fileHashService;

        Logger = logger;
        _fileStore = fileStore;
        _sorter = sorter;
        Connection = conn;
        _os = os;
        _garbageCollectorRunner = garbageCollectorRunner;
    }

    /// <summary>
    /// Helper constructor that takes only a service provider, and resolves the dependencies from it.
    /// </summary>
    /// <param name="provider"></param>
    protected ALoadoutSynchronizer(IServiceProvider provider) : this(
        provider,
        provider.GetRequiredService<ILogger<ALoadoutSynchronizer>>(),
        provider.GetRequiredService<IFileStore>(),
        provider.GetRequiredService<ISorter>(),
        provider.GetRequiredService<IConnection>(),
        provider.GetRequiredService<IOSInformation>(),
        provider.GetRequiredService<IFileHashesService>(),
        provider.GetRequiredService<IGarbageCollectorRunner>()
    )
    { }

    private void CleanDirectories(IEnumerable<GamePath> directoriesWithDeletions, GameInstallation installation)
    {
        // A folder may also contain ignored files, saves or recently written data
        // absent from the index. Only remove empty ancestors of files actually deleted.
        var candidates = new HashSet<GamePath>();
        foreach (var folder in directoriesWithDeletions)
            for (var path = folder; path != path.GetRootComponent && candidates.Add(path); path = path.Parent) { }

        foreach (var folder in candidates.OrderByDescending(p => p.Path.ToString().Length))
        {
            var path = installation.Locations.ToAbsolutePath(folder);
            try
            {
                if (!path.DirectoryExists() || path.EnumerateFiles(recursive: false).Any() ||
                    path.EnumerateDirectories(recursive: false).Any()) continue;
                path.DeleteDirectory(recursive: false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Logger.LogDebug(e, "Keeping directory {Path}", path);
            }
        }
    }

    #region ILoadoutSynchronizer Implementation

    /// <summary>
    /// Gets or creates the override group.
    /// </summary>
    protected LoadoutOverridesGroupId GetOrCreateOverridesGroup(ITransaction tx, Loadout.ReadOnly loadout)
    {
        if (LoadoutOverridesGroup.FindByOverridesFor(loadout.Db, loadout.Id).TryGetFirst(out var found))
            return found;

        var newOverrides = new LoadoutOverridesGroup.New(tx, out var id)
        {
            OverridesForId = loadout,
            LoadoutItemGroup = new LoadoutItemGroup.New(tx, id)
            {
                IsGroup = true,
                LoadoutItem = new LoadoutItem.New(tx, id)
                {
                    Name = UiText.OverrideGroup,
                    LoadoutId = loadout.Id,
                },
            },
        };

        return newOverrides.Id;
    }

    private class LoadoutItemGroupComparer : IEqualityComparer<LoadoutItemGroup.ReadOnly>, IAlternateEqualityComparer<EntityId, LoadoutItemGroup.ReadOnly>
    {
        public static readonly IEqualityComparer<LoadoutItemGroup.ReadOnly> Instance = new LoadoutItemGroupComparer();

        public bool Equals(LoadoutItemGroup.ReadOnly x, LoadoutItemGroup.ReadOnly y) => x.Id.Equals(y.Id);
        public int GetHashCode(LoadoutItemGroup.ReadOnly item) => item.Id.GetHashCode();
        public bool Equals(EntityId alternate, LoadoutItemGroup.ReadOnly other) => other.Id.Equals(alternate);
        public int GetHashCode(EntityId alternate) => alternate.GetHashCode();
        public LoadoutItemGroup.ReadOnly Create(EntityId alternate) => throw new NotSupportedException();
    }

    public Dictionary<GamePath, SyncNode> BuildSyncTree<T>(T latestDiskState, T previousDiskState, Loadout.ReadOnly loadout) where T : IEnumerable<PathPartPair>
    {
        Dictionary<GamePath, SyncNode> syncTree = new();
        HashSet<GamePath> deleted = [];

        foreach (var tuple in CurrentWinningFiles(loadout.LoadoutId))
        {
            var itemType = ToItemType(tuple.ItemType);

            var gamePath = new GamePath(tuple.Location, tuple.Path);
            if (itemType == LoadoutSourceItemType.Deleted)
            {
                deleted.Add(gamePath);
                continue;
            }
            if (gamePath == default(GamePath)) throw new Exception($"Item of type `{itemType}` with ID `{tuple.Id}` has no valid game path!");

            ref var syncTreeEntry = ref CollectionsMarshal.GetValueRefOrAddDefault(syncTree, gamePath, out var exists);
            Debug.Assert(!exists, "query should not return duplicate items");

            if (exists)
            {
                Logger.LogWarning("Duplicate file for `{Path}`: {Item}", gamePath, tuple);
                continue;
            }

            var loadoutPart = itemType switch
            {
                LoadoutSourceItemType.Game => new SyncNodePart
                {
                    Hash = tuple.Hash,
                    Size = tuple.Size,
                    LastModifiedTicks = 0,
                },
                LoadoutSourceItemType.Loadout => new SyncNodePart
                {
                    EntityId = tuple.Id,
                    Hash = tuple.Hash,
                    Size = tuple.Size,
                    LastModifiedTicks = 0,
                },
                LoadoutSourceItemType.Intrinsic => default(SyncNodePart),
                LoadoutSourceItemType.Deleted => throw new UnreachableException("Deleted files should've been filtered out"),
            };

            syncTreeEntry = new SyncNode
            {
                SourceItemType = itemType,
                Loadout = loadoutPart,
            };
        }

        MergeLocalGameFiles(loadout, syncTree, deleted);
        MergeStates(latestDiskState, previousDiskState, syncTree);
        return syncTree;
    }

    /// <inheritdoc />
    public void MergeStates(IEnumerable<PathPartPair> currentState, IEnumerable<PathPartPair> previousTree, Dictionary<GamePath, SyncNode> loadoutItems)
    {
        foreach (var node in previousTree)
        {
            ref var existing = ref CollectionsMarshal.GetValueRefOrAddDefault(loadoutItems, node.Path, out var exists);
            if (exists)
            {
                existing.Previous = node.Part;
            }
            else
            {
                existing = new SyncNode
                {
                    Previous = node.Part,
                };
            }
        }

        foreach (var node in currentState)
        {
            ref var existing = ref CollectionsMarshal.GetValueRefOrAddDefault(loadoutItems, node.Path, out var exists);
            if (exists)
            {
                existing.Disk = node.Part;
            }
            else
            {
                existing = new SyncNode
                {
                    Disk = node.Part,
                };
            }
        }
    }

    /// <inheritdoc />
    public async Task<Dictionary<GamePath, SyncNode>> BuildSyncTree(Loadout.ReadOnly loadout)
    {
        var metadata = await ReindexState(loadout.InstallationInstance);

        var currentItems = GetDiskStateForGame(metadata);
        var prevItems = ((ILoadoutSynchronizer)this).GetPreviouslyAppliedDiskState(metadata);

        var tree = BuildSyncTree(currentItems, prevItems, loadout);
        if (!metadata.Contains(GameInstallMetadata.LastSyncedLoadout))
            MergeInactiveBaseline(loadout, tree);
        return tree;
    }

    /// <summary>
    /// This is a highly optimized way to load all the disk state for a game. It's a sorted merge
    /// join over all the required attributes for the results
    /// </summary>
    public unsafe List<PathPartPair> GetDiskStateForGame(Sdk.Games.GameInstallMetadata.ReadOnly metadata)
    {
        var db = metadata.Db;
        var pairs = new List<PathPartPair>();
        var mainAttrId = db.AttributeCache.GetAttributeId(DiskStateEntry.GameId.Id);
        var pathAttrId = db.AttributeCache.GetAttributeId(DiskStateEntry.Path.Id);
        var hashAttrId = db.AttributeCache.GetAttributeId(DiskStateEntry.Hash.Id);
        var sizeAttrId = db.AttributeCache.GetAttributeId(DiskStateEntry.Size.Id);
        var lastModifiedAttrId = db.AttributeCache.GetAttributeId(DiskStateEntry.LastModified.Id);

        // We start with a single reference iterator, that points to the game data we are trying to access
        // Since this data will return results sorted by E (entry Id) we can merge join to any other data 
        // that is sorted in the same order
        using var iterator = db.LightweightDatoms(SliceDescriptor.Create(mainAttrId, metadata));

        // Now we have iterators for each field to load
        using var pathIterator = db.LightweightDatoms(SliceDescriptor.Create(pathAttrId));
        using var hashIterator = db.LightweightDatoms(SliceDescriptor.Create(hashAttrId));
        using var sizeIterator = db.LightweightDatoms(SliceDescriptor.Create(sizeAttrId));
        using var lastModifiedIterator = db.LightweightDatoms(SliceDescriptor.Create(lastModifiedAttrId));

        // For each entry in the main iterator
        while (iterator.MoveNext())
        {
            // Fast-forward the other iterators to the same entry
            pathIterator.FastForwardTo(iterator.KeyPrefix.E);
            hashIterator.FastForwardTo(iterator.KeyPrefix.E);
            sizeIterator.FastForwardTo(iterator.KeyPrefix.E);
            lastModifiedIterator.FastForwardTo(iterator.KeyPrefix.E);

            // Get the location id for the path
            var locationId = MemoryMarshal.Read<LocationId>(pathIterator.ValueSpan.SliceFast(sizeof(EntityId)));
            var pathSpan = pathIterator.ValueSpan.SliceFast(sizeof(EntityId) + sizeof(LocationId));
            // The number of paths in a loadout don't often change much, so we'll put them all through a cache pool, which will
            // allow us to not have to create UTF16 strings on every load of the data
            var pathStr = _fileNamePool.GetOrAdd(pathSpan, Encoding.UTF8);
            var gamePath = new GamePath(locationId, RelativePath.CreateUnsafe(pathStr));

            var pathPartPair = new PathPartPair
            {
                Path = gamePath,
                Part = new SyncNodePart
                {
                    EntityId = iterator.KeyPrefix.E,
                    Hash = MemoryMarshal.Read<Hash>(hashIterator.ValueSpan),
                    Size = MemoryMarshal.Read<Size>(sizeIterator.ValueSpan),
                    LastModifiedTicks = MemoryMarshal.Read<long>(lastModifiedIterator.ValueSpan),
                },
            };
            pairs.Add(pathPartPair);
        }
        return pairs;
    }

    private static IEnumerable<PathPartPair> DiskStateToPathPartPair<T>(T entries)
        where T : IEnumerable<DiskStateEntry.ReadOnly>
    {
        foreach (var entry in entries)
        {
            yield return new PathPartPair
            {
                Path = entry.Path,
                Part = new SyncNodePart
                {
                    EntityId = entry.Id,
                    Hash = entry.Hash,
                    Size = entry.Size,
                    LastModifiedTicks = entry.LastModified.UtcTicks,
                },
            };
        }
    }

    /// <inheritdoc />
    public void ProcessSyncTree(Dictionary<GamePath, SyncNode> tree)
    {
        foreach (var path in tree.Keys)
        {
            // TODO: sucks that we have to do a lookup here, but we have no way to get the ref to the value otherwise
            ref var item = ref CollectionsMarshal.GetValueRefOrNullRef(tree, path);

            var signature = SignatureBuilder.Build(
                diskHash: item.HaveDisk ? item.Disk.Hash : Optional<Hash>.None,
                prevHash: item.HavePrevious ? item.Previous.Hash : Optional<Hash>.None,
                loadoutHash: item.HaveLoadout && item.Loadout.Hash != Hash.Zero ? item.Loadout.Hash : Optional<Hash>.None,
                diskArchived: item.HaveDisk && HaveArchive(item.Disk.Hash),
                prevArchived: item.HavePrevious && HaveArchive(item.Previous.Hash),
                loadoutArchived: item.Loadout.Hash != Hash.Zero && HaveArchive(item.Loadout.Hash),
                pathIsIgnored: IsIgnoredBackupPath(path),
                item.SourceItemType);

            item.Signature = signature;
            item.Actions = ActionMapping.MapActions(signature);
        }
    }

    /// <inheritdoc />
    public async Task<Loadout.ReadOnly> RunActions(Dictionary<GamePath, SyncNode> syncTree, Loadout.ReadOnly loadout, SynchronizeLoadoutJob? job = null)
    {
        ArgumentNullException.ThrowIfNull(syncTree);
        using var _ = await _lock.LockAsync();
        using var tx = Connection.BeginTransaction();
        var gameMetadataId = loadout.InstallationId;
        var locations = loadout.InstallationInstance.Locations;
        using var files = new ApplyFiles(loadout.InstallationInstance, Logger);
        files.Bind(loadout.Rebase().Installation);
        var generated = await PrepareConfigurations(loadout, syncTree, tx, job?.ApprovedOrder).ConfigureAwait(false);
        HashSet<GamePath> foldersWithDeletedFiles = [];
        EntityId? overridesGroup = null;

        foreach (var action in ActionsInOrder)
        {
            switch (action)
            {
                case Actions.DoNothing:
                    break;

                case Actions.BackupFile:
                    job?.SetStatus(UiText.StepBackup);
                    await ActionBackupNewFiles(loadout.InstallationInstance, loadout.InstallationId, syncTree);
                    break;

                case Actions.IngestFromDisk:
                    job?.SetStatus(UiText.StepExternal);
                    ActionIngestFromDisk(syncTree, loadout, tx, ref overridesGroup);
                    break;

                case Actions.AdaptLoadout:
                    job?.SetStatus(UiText.StepUpdate);
                    // External settings were merged with the new profile in PrepareConfigurations.
                    break;

                case Actions.DeleteFromDisk:
                    job?.SetStatus(UiText.StepExtract);
                    await files.PublishAsync(syncTree, generated, _fileStore, loadout.Id.ToString(),
                        loadout.Db.BasisTxId.ToString(), p => job?.SetStatus($"({p.Current}/{p.Max}) {UiText.StepExtract}")).ConfigureAwait(false);
                    job?.SetStatus(UiText.StepDelete);
                    ActionDeleteFromDisk(syncTree, tx, gameMetadataId, foldersWithDeletedFiles, job);
                    break;

                case Actions.ExtractToDisk:
                    RecordExtractedFiles(syncTree, locations, tx, gameMetadataId);
                    break;

                case Actions.WriteIntrinsic:
                    job?.SetStatus(UiText.StepIntrinsic);
                    RecordConfigurations(generated, syncTree, locations, tx, gameMetadataId);
                    break;

                case Actions.AddReifiedDelete:
                    job?.SetStatus(UiText.StepRemoved);
                    ActionAddReifiedDelete(syncTree, loadout, tx, ref overridesGroup);
                    break;

                case Actions.WarnOfUnableToExtract:
                    WarnOfUnableToExtract(syncTree);
                    break;

                case Actions.WarnOfConflict:
                    WarnOfConflict(syncTree);
                    break;

                default:
                    throw new InvalidOperationException($"Unknown action: {action}");
            }
        }

        job?.SetStatus(UiText.StepRecord);

        tx.Add(gameMetadataId, Sdk.Games.GameInstallMetadata.LastSyncedLoadout, loadout.Id);
        tx.Add(gameMetadataId, Sdk.Games.GameInstallMetadata.LastSyncedLoadoutTransaction, EntityId.From(tx.ThisTxId.Value));
        tx.Add(gameMetadataId, Sdk.Games.GameInstallMetadata.LastScannedDiskStateTransaction, EntityId.From(tx.ThisTxId.Value));
        tx.Add(loadout.Id, Loadout.LastAppliedDateTime, DateTime.UtcNow);
        await tx.Commit();
        await files.CommittedAsync().ConfigureAwait(false);

        loadout = loadout.Rebase();

        // Clean up empty directories
        if (foldersWithDeletedFiles.Count > 0)
        {
            CleanDirectories(foldersWithDeletedFiles, loadout.InstallationInstance);
        }

        job?.SetStatus(UiText.StepCleanup);
        await _garbageCollectorRunner.RunAsync();


        return loadout;
    }

    /// <summary>
    /// Updates the locator IDs on the loadout if the game has been updated by the store.
    /// This should be called before building the sync tree.
    /// </summary>
    private async ValueTask<Loadout.ReadOnly> UpdateLocatorIds(Loadout.ReadOnly loadout)
    {
        var locator = loadout.InstallationInstance.LocatorResult.Locator;
        if (!locator.TryLocate(loadout.Game, out var gameLocatorResult))
        {
            // NOTE(erri120): It would be very odd if we re-query the game, and it's not installed anymore
            Logger.LogCritical("Found no installation of the game `{Store}`/`{Game}` anymore!", loadout.Installation.Store, loadout.Game.DisplayName);
            return loadout;
        }

        var metadataLocatorIds = gameLocatorResult.LocatorIds;
        var newLocatorIds = metadataLocatorIds.Distinct().ToArray();

        if (newLocatorIds.Length != metadataLocatorIds.Length)
            Logger.LogWarning("Found duplicate locator IDs `{LocatorIds}` on gameLocatorResult for game `{Game}` while updating locator IDs", metadataLocatorIds, loadout.InstallationInstance.Game.DisplayName);

        var locatorsToAdd = newLocatorIds.Except(loadout.LocatorIds).ToArray();
        var locatorsToRemove = loadout.LocatorIds.Except(newLocatorIds).ToArray();

        // No reason to change the loadout if the version is the same
        if (locatorsToAdd.Length == 0 && locatorsToRemove.Length == 0)
            return loadout;

        if (Logger.IsEnabled(LogLevel.Information))
        {
            var sCurrent = loadout.LocatorIds.Select(x => x.Value).ToArray();
            var sToAdd = locatorsToAdd.Select(x => x.Value).ToArray();
            var sToRemove = locatorsToRemove.Select(x => x.Value).ToArray();
            Logger.LogInformation("Locator IDs changed Current=`{CurrentIds}` ToAdd=`{ToAdd}` ToRemove=`{ToRemove}`", sCurrent, sToAdd, sToRemove);
        }

        using var tx = Connection.BeginTransaction();

        if (_fileHashService.TryGetVanityVersion((gameLocatorResult.Store, newLocatorIds), out var vanityVersion))
        {
            tx.Add(loadout, Loadout.GameVersion, vanityVersion);
        }
        else
        {
            tx.Add(loadout, Loadout.GameVersion, VanityVersion.DefaultValue);
            Logger.LogWarning("Found no vanity version for locator IDs `{LocatorIds}` (`{Store}`)", newLocatorIds, gameLocatorResult.Store);
        }

        foreach (var id in locatorsToRemove)
            tx.Retract(loadout, Loadout.LocatorIds, id);
        foreach (var id in locatorsToAdd)
            tx.Add(loadout, Loadout.LocatorIds, id);

        var result = await tx.Commit();
        return loadout.Rebase(result.Db);
    }

    private async ValueTask<Loadout.ReadOnly> ReprocessOverrides(Loadout.ReadOnly loadout)
    {
        var source = _fileHashService.Current;
        var versionFiles = _fileHashService
            .GetGameFiles((loadout.Installation.Store, loadout.LocatorIds.ToArray()))
            .ToLookup(file => file.Path);

        // A store patch can introduce a path already occupied by an external edit.
        // Keep explicit deletions and any ambiguous or different content in the profile.
        bool MatchesManifest(LoadoutItemWithTargetPath.ReadOnly item)
        {
            if (!item.TryGetAsLoadoutFile(out var file) || file.Hash == Hash.Zero) return false;
            GamePath path = item.TargetPath;
            return versionFiles.Contains(path) &&
                   versionFiles[path].All(expected => expected.Hash == file.Hash && expected.Size == file.Size);
        }

        // Find all files in the overrides that match a path in the new files
        var toDelete = LoadoutItem.FindByLoadout(loadout.Db, loadout)
            .OfTypeLoadoutItemGroup().OfTypeLoadoutOverridesGroup()
            .SelectMany(group => group.AsLoadoutItemGroup().Children.OfTypeLoadoutItemWithTargetPath())
            .Where(MatchesManifest)
            .ToArray();

        // No files to process, return early
        if (toDelete.Length == 0 || !ReferenceEquals(source, _fileHashService.Current))
            return loadout;

        using var tx = Connection.BeginTransaction();
        var gameMetadataId = loadout.InstallationId;

        // Delete all the matching override files
        foreach (var file in toDelete)
        {
            tx.Delete(file, recursive: false);

            // The backed up file is being 'promoted' to a game file, which needs
            // to be rooted explicitly in case the user uses a feature like 'undo'
            // to roll back a game version on a store (like Xbox/Epic) which does
            // not support downloading non-current version(s).
            if (!file.TryGetAsLoadoutFile(out var loadoutFile))
                continue;

            _ = new GameBackedUpFile.New(tx)
            {
                Hash = loadoutFile.Hash,
                GameInstallId = gameMetadataId,
            };
        }

        var result = await tx.Commit();
        return loadout.Rebase(result.Db);
    }

    /// <summary>
    /// Alternative to <see cref="RunActions"/> that ignores changes and optionally clears the last sync loadout metadata
    /// </summary>
    public async Task RunActions(Dictionary<GamePath, SyncNode> syncTree, GameInstallation gameInstallation)
    {
        ArgumentNullException.ThrowIfNull(syncTree);
        ArgumentNullException.ThrowIfNull(gameInstallation);
        using var _ = await _lock.LockAsync();
        using var tx = Connection.BeginTransaction();

        var metadata = _gameRegistry.ForceGetMetadata(gameInstallation);
        var locations = gameInstallation.Locations;
        using var files = new ApplyFiles(gameInstallation, Logger);
        files.Bind(metadata);

        HashSet<GamePath> foldersWithDeletedFiles = [];

        foreach (var action in ActionsInOrder)
        {
            switch (action)
            {
                case Actions.DoNothing:
                    break;

                case Actions.BackupFile:
                    await ActionBackupNewFiles(gameInstallation, metadata, syncTree);
                    break;

                case Actions.AdaptLoadout:
                    if (ApplicationConstants.IsDebug && syncTree.Any(n => n.Value.Actions.HasFlag(Actions.AdaptLoadout)))
                        throw new InvalidOperationException("Cannot adapt loadout when not in a loadout context");
                    break;

                case Actions.WriteIntrinsic:
                    if (ApplicationConstants.IsDebug && syncTree.Any(n => n.Value.Actions.HasFlag(Actions.AdaptLoadout)))
                        throw new InvalidOperationException("Cannot adapt loadout when not in a loadout context");
                    break;

                case Actions.IngestFromDisk:
                    if (ApplicationConstants.IsDebug && syncTree.Any(n => n.Value.Actions.HasFlag(Actions.IngestFromDisk)))
                        throw new InvalidOperationException("Cannot ingest files from disk when not in a loadout context");
                    break;

                case Actions.DeleteFromDisk:
                    await files.PublishAsync(syncTree, [], _fileStore, "reset", metadata.Db.BasisTxId.ToString(), null).ConfigureAwait(false);
                    ActionDeleteFromDisk(syncTree, tx, metadata, foldersWithDeletedFiles);
                    break;

                case Actions.ExtractToDisk:
                    RecordExtractedFiles(syncTree, locations, tx, metadata);
                    break;

                case Actions.AddReifiedDelete:
                    if (ApplicationConstants.IsDebug && syncTree.Any(n => n.Value.Actions.HasFlag(Actions.AddReifiedDelete)))
                        throw new InvalidOperationException("Cannot add reified deletes when not in a loadout context");
                    break;

                case Actions.WarnOfUnableToExtract:
                    WarnOfUnableToExtract(syncTree);
                    break;

                case Actions.WarnOfConflict:
                    WarnOfConflict(syncTree);
                    break;

                default:
                    throw new InvalidOperationException($"Unknown action: {action}");
            }
        }

        if (metadata.Contains(Sdk.Games.GameInstallMetadata.LastSyncedLoadout))
        {
            tx.Retract(metadata, Sdk.Games.GameInstallMetadata.LastSyncedLoadout, (EntityId)metadata.LastSyncedLoadout);
            tx.Retract(metadata, Sdk.Games.GameInstallMetadata.LastSyncedLoadoutTransaction, (EntityId)metadata.LastSyncedLoadoutTransaction);
        }

        tx.Add(metadata, Sdk.Games.GameInstallMetadata.LastScannedDiskStateTransaction, EntityId.From(tx.ThisTxId.Value));

        await tx.Commit();
        await files.CommittedAsync().ConfigureAwait(false);

        // Clean up empty directories
        if (foldersWithDeletedFiles.Count > 0)
        {
            CleanDirectories(foldersWithDeletedFiles, gameInstallation);
        }
    }

    private void WarnOfConflict(Dictionary<GamePath, SyncNode> tree)
    {

        foreach (var (path, node) in tree)
        {
            if (!node.Actions.HasFlag(Actions.WarnOfConflict))
                continue;
            Logger.LogWarning("Conflict in {Path}", path);
        }
    }

    private void WarnOfUnableToExtract(Dictionary<GamePath, SyncNode> groupings)
    {
        foreach (var (path, node) in groupings)
        {
            if (!node.Actions.HasFlag(Actions.WarnOfUnableToExtract))
                continue;
            Logger.LogWarning("Unable to extract {Path}", path);
        }
    }

    private void ActionAddReifiedDelete(Dictionary<GamePath, SyncNode> groupings, Loadout.ReadOnly loadout, ITransaction tx, ref EntityId? overridesGroup)
    {

        foreach (var (path, node) in groupings)
        {
            if (!node.Actions.HasFlag(Actions.AddReifiedDelete))
                continue;

            overridesGroup ??= GetOrCreateOverridesGroup(tx, loadout);

            // If this is not a new entity, we may have a matching file in the overrides group already
            if (!overridesGroup.Value.InPartition(PartitionId.Temp))
            {
                var group = LoadoutOverridesGroup.Load(loadout.Db, overridesGroup.Value);
                var foundMatch = group.AsLoadoutItemGroup().Children
                    .OfTypeLoadoutItemWithTargetPath()
                    .TryGetFirst(p => p.TargetPath == path, out var match);

                if (foundMatch)
                {

                    // A delete of a delete does nothing
                    if (match.TryGetAsDeletedFile(out var _))
                        continue;

                    // If we found a match, we need to remove the entity itself
                    tx.Delete(match, recursive: false);
                    continue;
                }
            }

            _ = new DeletedFile.New(tx, out var id)
            {
                Reason = "Reified delete",
                LoadoutItemWithTargetPath = new LoadoutItemWithTargetPath.New(tx, id)
                {
                    TargetPath = path.ToGamePathParentTuple(loadout.Id),
                    LoadoutItem = new LoadoutItem.New(tx, id)
                    {
                        Name = path.FileName,
                        ParentId = overridesGroup.Value,
                        LoadoutId = loadout.Id,
                    },
                },
            };
        }
    }

    private void RecordExtractedFiles(Dictionary<GamePath, SyncNode> groupings, GameLocations gameLocations, ITransaction tx, EntityId gameMetadataId)
    {
        var isUnix = _os.IsUnix();
        foreach (var (gamePath, node) in groupings)
        {
            if (!node.Actions.HasFlag(Actions.ExtractToDisk))
                continue;

            var resolvedPath = gameLocations.ToAbsolutePath(gamePath);
            var writeTimeUtc = new DateTimeOffset(resolvedPath.FileInfo.LastWriteTimeUtc);

            // Reuse the old disk state entry if it exists
            if (node.HaveDisk)
            {
                var id = node.Disk.EntityId;
                tx.Add(id, DiskStateEntry.Hash, node.Loadout.Hash);
                tx.Add(id, DiskStateEntry.Size, node.Loadout.Size);
                tx.Add(id, DiskStateEntry.LastModified, writeTimeUtc);
            }
            else
            {
                _ = new DiskStateEntry.New(tx, tx.TempId(DiskStateEntry.EntryPartition))
                {
                    Path = gamePath.ToGamePathParentTuple(gameMetadataId),
                    Hash = node.Loadout.Hash,
                    Size = node.Loadout.Size,
                    LastModified = writeTimeUtc,
                    GameId = gameMetadataId,
                };
            }


            // And mark them as executable if necessary, on Unix
            if (!isUnix)
                continue;

            var ext = resolvedPath.Extension.ToString().ToUpperInvariant();
            if (ext is not ("" or ".SH" or ".BIN" or ".RUN" or ".PY" or ".PL" or ".PHP" or ".RB" or ".OUT"
                or ".ELF")) continue;

            // Note (Sewer): I don't think we'd ever need anything other than just 'user' execute, but you can never
            // be sure. Just in case, I'll throw in group and other to match 'chmod +x' behaviour.
            var currentMode = resolvedPath.GetUnixFileMode();
            resolvedPath.SetUnixFileMode(currentMode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
    }

    private void ActionDeleteFromDisk(
        Dictionary<GamePath, SyncNode> groupings,
        ITransaction tx,
        GameInstallMetadataId gameMetadataId,
        HashSet<GamePath> foldersWithDeletedFiles,
        SynchronizeLoadoutJob? job = null)
    {
        var itemIndex = 0;

        var deleteFileCount = groupings.Sum(static x => x.Value.Actions.HasFlag(Actions.DeleteFromDisk) ? 1 : 0);

        // Files were already moved to reversible sidecars during publication.
        foreach (var (path, node) in groupings)
        {
            if (!node.Actions.HasFlag(Actions.DeleteFromDisk))
                continue;

            if (itemIndex % 1000f == 0)
                job?.SetStatus($"({itemIndex}/{deleteFileCount}) {UiText.StepDelete}");
            itemIndex++;

            // Only delete the entry if we're not going to replace it
            if (!node.Actions.HasFlag(Actions.ExtractToDisk))
            {
                foldersWithDeletedFiles.Add(path.Parent);

                var id = node.Disk.EntityId;
                tx.Retract(id, DiskStateEntry.Path, ((EntityId)gameMetadataId, path.LocationId, path.Path));
                tx.Retract(id, DiskStateEntry.Hash, node.Disk.Hash);
                tx.Retract(id, DiskStateEntry.Size, node.Disk.Size);
                tx.Retract(id, DiskStateEntry.LastModified, new DateTimeOffset(node.Disk.LastModifiedTicks, TimeSpan.Zero));
                tx.Retract(id, DiskStateEntry.Game, (EntityId)gameMetadataId);
            }
        }
    }

    public record struct AddedEntry
    {
        public required LoadoutItem.New LoadoutItem { get; init; }
        public required LoadoutItemWithTargetPath.New LoadoutItemWithTargetPath { get; init; }
        public required LoadoutFile.New LoadoutFileEntry { get; init; }
    }

    private bool ActionIngestFromDisk(Dictionary<GamePath, SyncNode> syncTree, Loadout.ReadOnly loadout, ITransaction tx, ref EntityId? overridesGroupId)
    {
        overridesGroupId ??= GetOrCreateOverridesGroup(tx, loadout);
        var newGroup = true;
        LoadoutItemGroup.ReadOnly? overridesGroup = null;
        if (!overridesGroupId.Value.InPartition(PartitionId.Temp))
        {
            newGroup = false;
            overridesGroup = LoadoutItemGroup.Load(loadout.Db, overridesGroupId.Value);
        }

        var ingestedFiles = false;

        foreach (var (path, node) in syncTree)
        {
            if (!node.Actions.HasFlag(Actions.IngestFromDisk))
                continue;

            // If the overrides group is not new, we need to check if the file is already in the overrides group
            if (!newGroup)
            {
                var existingRecord = overridesGroup!.Value.Children
                    .OfTypeLoadoutItemWithTargetPath()
                    .FirstOrOptional(c => c.TargetPath == path);

                if (existingRecord.HasValue)
                {
                    // Update the disk entry
                    tx.Add(node.Disk.EntityId, DiskStateEntry.LastModified, new DateTimeOffset(node.Disk.LastModifiedTicks, TimeSpan.Zero));

                    // Update the file entry
                    tx.Add(existingRecord.Value.Id, LoadoutFile.Hash, node.Disk.Hash);
                    tx.Add(existingRecord.Value.Id, LoadoutFile.Size, node.Disk.Size);

                    // Mark that we ingested a file
                    ingestedFiles = true;

                    // Skip the rest of this process
                    continue;
                }
            }

            // Entry was added
            var id = tx.TempId();
            var loadoutItem = new LoadoutItem.New(tx, id)
            {
                ParentId = overridesGroupId.Value,
                LoadoutId = loadout.Id,
                Name = path.FileName,
            };
            var loadoutItemWithTargetPath = new LoadoutItemWithTargetPath.New(tx, id)
            {
                LoadoutItem = loadoutItem,
                TargetPath = path.ToGamePathParentTuple(loadout.Id),
            };

            _ = new LoadoutFile.New(tx, id)
            {
                LoadoutItemWithTargetPath = loadoutItemWithTargetPath,
                Hash = node.Disk.Hash,
                Size = node.Disk.Size,
            };
            tx.Add(node.Disk.EntityId, DiskStateEntry.LastModified, new DateTimeOffset(node.Disk.LastModifiedTicks, TimeSpan.Zero));
            ingestedFiles = true;
        }

        return ingestedFiles;
    }

    /// <summary>Check the recovery marker even for a profile whose database revision looks current.</summary>
    public static bool HasInterruptedApply(GameInstallation installation)
    {
        try
        {
            ApplyFiles.ThrowIfInterrupted(installation);
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <inheritdoc />
    public virtual async Task<Loadout.ReadOnly> Synchronize(Loadout.ReadOnly loadout, SynchronizeLoadoutJob? job = null)
    {
        loadout = loadout.Rebase();

        ApplyFiles.ThrowIfInterrupted(loadout.InstallationInstance);
        // Update locator IDs before building the sync tree
        loadout = await UpdateLocatorIds(loadout);

        // If we are swapping loadouts, then we need to synchronize the previous loadout first to ingest
        // any changes, then we can apply the new loadout.
        if (Sdk.Games.GameInstallMetadata.LastSyncedLoadout.TryGetValue(loadout.Installation, out var lastAppliedId) && lastAppliedId != loadout.Id)
        {
            var prevLoadout = Loadout.Load(loadout.Db, lastAppliedId);
            if (prevLoadout.IsValid())
            {
                // Reject a broken target before removing a working profile from disk.
                if (IntrinsicFiles(loadout).Count > 0)
                {
                    var pending = await BuildSyncTree(loadout);
                    ProcessSyncTree(pending);
                    await PrepareConfigurations(loadout, pending, tx: null, job?.ApprovedOrder).ConfigureAwait(false);
                }
                await _loadoutManager.DeactivateCurrentLoadout(loadout.InstallationInstance);
                await _loadoutManager.ActivateLoadout(loadout);
                return loadout.Rebase();
            }
        }

        job?.SetStatus(UiText.StepCollect);
        var tree = await BuildSyncTree(loadout);
        ProcessSyncTree(tree);
        loadout = await RunActions(tree, loadout, job);

        // Move any override files that now match game files after sync
        loadout = await ReprocessOverrides(loadout);
        return loadout;
    }

    public async Task<GameInstallMetadata.ReadOnly> RescanFiles(GameInstallation gameInstallation)
    {
        // Make sure the file hashes are up to date
        await _fileHashService.GetFileHashesDb();
        return await ReindexState(gameInstallation);
    }

    /// <summary>
    /// All actions, in execution order.
    /// </summary>
    private static readonly Actions[] ActionsInOrder = Enum.GetValues<Actions>().OrderBy(a => (ushort)a).ToArray();

    /// <summary>
    /// Returns true if the given hash has been archived.
    /// </summary>
    protected bool HaveArchive(Hash hash)
    {
        return _fileStore.HaveFile(hash).Result;
    }

    /// <summary>
    /// Returns true if the loadout state doesn't match the last scanned disk state.
    /// </summary>
    public bool ShouldSynchronize(Loadout.ReadOnly loadout, IEnumerable<PathPartPair> previousDiskState, IEnumerable<PathPartPair> lastScannedDiskState)
    {
        var syncTree = BuildSyncTree(lastScannedDiskState, previousDiskState, loadout);
        // Process the sync tree to get the actions populated in the nodes
        ProcessSyncTree(syncTree);

        return syncTree.Values.Any(node => node.SourceItemType != LoadoutSourceItemType.Intrinsic
            ? node.Actions != Actions.DoNothing
            : node.Disk.Hash != node.Previous.Hash) || OrderChanged(loadout);
    }

    /// <inheritdoc />
    public async Task<FileDiffTree> LoadoutToDiskDiffAsync(Loadout.ReadOnly loadout, List<PathPartPair> previousDiskState, List<PathPartPair> lastScannedDiskState)
    {
        var syncTree = BuildSyncTree(lastScannedDiskState, previousDiskState, loadout);
        // Process the sync tree to get the actions populated in the nodes
        ProcessSyncTree(syncTree);

        var generated = await PrepareConfigurations(loadout, syncTree, tx: null);
        List<KeyValuePair<GamePath, DiskDiffEntry>> diffs = [];

        foreach (var (path, node) in syncTree)
        {
            var actions = node.Actions;
            DiskDiffEntry entry;

            if (node.SourceItemType == LoadoutSourceItemType.Intrinsic)
            {
                if (generated.TryGetValue(path, out var bytes))
                    entry = new DiskDiffEntry
                    {
                        Hash = Xx3Hasher.Hash(bytes),
                        Size = Size.FromLong(bytes.LongLength),
                        ChangeType = node.HaveDisk ? FileChangeType.Modified : FileChangeType.Added,
                        GamePath = path,
                    };
                else if (node.HaveDisk)
                    entry = new DiskDiffEntry
                    {
                        Hash = node.Disk.Hash,
                        Size = node.Disk.Size,
                        ChangeType = FileChangeType.None,
                        GamePath = path,
                    };
                else continue;
            }
            else if (actions.HasFlag(Actions.DoNothing))
            {
                entry = new DiskDiffEntry
                {
                    Hash = node.Loadout.Hash,
                    Size = node.Loadout.Size,
                    ChangeType = FileChangeType.None,
                    GamePath = path,
                };
            }
            else if (actions.HasFlag(Actions.WarnOfUnableToExtract))
            {
                entry = new DiskDiffEntry
                {
                    Hash = node.Loadout.Hash,
                    Size = node.Loadout.Size,
                    ChangeType = FileChangeType.Added,
                    GamePath = path,
                };
            }
            else if (actions.HasFlag(Actions.ExtractToDisk))
            {
                entry = new DiskDiffEntry
                {
                    Hash = node.Loadout.Hash,
                    Size = node.Loadout.Size,
                    // If paired with a delete action, this is a modified file not a new one
                    ChangeType = actions.HasFlag(Actions.DeleteFromDisk) ? FileChangeType.Modified : FileChangeType.Added,
                    GamePath = path,
                };
            }
            else if (actions.HasFlag(Actions.DeleteFromDisk))
            {
                entry = new DiskDiffEntry
                {
                    Hash = node.Disk.Hash,
                    Size = node.Disk.Size,
                    ChangeType = FileChangeType.Removed,
                    GamePath = path,
                };
            }
            else if (actions.HasFlag(Actions.IngestFromDisk))
            {
                // File is already on disk and will not be changed
                entry = new DiskDiffEntry
                {
                    Hash = node.Disk.Hash,
                    Size = node.Disk.Size,
                    ChangeType = FileChangeType.None,
                    GamePath = path,
                };
            }
            else if (actions.HasFlag(Actions.AddReifiedDelete))
            {
                // File is not on disk and will not end up on disk, so don't show it
                continue;
            }
            else
            {
                // This really should become some sort of error state
                entry = new DiskDiffEntry
                {
                    Hash = Hash.Zero,
                    Size = Size.Zero,
                    ChangeType = FileChangeType.None,
                    GamePath = path,
                };
            }

            if (entry.ChangeType == FileChangeType.Modified && node.HaveDisk)
                entry = entry with { OriginalSize = node.Disk.Size };

            diffs.Add(KeyValuePair.Create(path, entry));
        }

        return FileDiffTree.Create(diffs);
    }

    /// <summary>
    /// Backs up any new files in the loadout.
    ///
    /// </summary>
    public virtual async Task ActionBackupNewFiles(GameInstallation installation, GameInstallMetadataId installMetadataId, Dictionary<GamePath, SyncNode> files)
    {
        var archivedFiles = new List<ArchivedFileEntry>();
        var pinnedFileHashes = new HashSet<Hash>();
        var reusedFiles = new Dictionary<GamePath, Hash>();
        foreach (var (gamePath, node) in files)
        {
            if (!node.HaveDisk) continue;
            var hash = node.Disk.Hash;
            if (!node.Actions.HasFlag(Actions.BackupFile))
            {
                // A file can already be archived by a mod or a different game. The
                // rules then skip BackupFile, even when replacing the only original.
                if (node.Actions.HasFlag(Actions.DeleteFromDisk) && await _fileStore.HaveFile(hash))
                    reusedFiles[gamePath] = hash;
                continue;
            }

            if (!pinnedFileHashes.Add(hash) || await _fileStore.HaveFile(hash)) continue;
            archivedFiles.Add(new ArchivedFileEntry
            {
                Size = node.Disk.Size,
                Hash = hash,
                StreamFactory = new NativeFileStreamFactory(installation.Locations.ToAbsolutePath(gamePath)),
            });
        }

        if (reusedFiles.Count != 0)
        {
            var manifest = _fileHashService.GetGameFiles((installation.LocatorResult.Store,
                installation.LocatorResult.LocatorIds.ToArray()));
            var hasManifest = false;
            foreach (var file in manifest)
            {
                hasManifest = true;
                if (reusedFiles.TryGetValue(file.Path, out var disk) && file.Hash == disk)
                    pinnedFileHashes.Add(disk);
            }
            if (!hasManifest)
            {
                var original = LocalGameFiles(GameInstallMetadata.Load(Connection.Db, installMetadataId));
                foreach (var (path, hash) in reusedFiles)
                    if (original.TryGetValue(path, out var part) && part.Hash == hash)
                        pinnedFileHashes.Add(hash);
            }
        }

        if (pinnedFileHashes.Count == 0) return;
        var totalSize = archivedFiles.Sum(static x => x.Size);
        if (totalSize > MaximumBackupSize)
        {
            var nodeSignatures = files
                .Where(static x => x.Value.Actions.HasFlag(Actions.BackupFile))
                .Select(static x => x.Value.Signature)
                .GroupBy(signature => signature)
                .Select(static grp => new { Signature = grp.Key, FileCount = grp.Count() })
                .ToList();

            Logger.LogError(
                """
                Cannot backup {FileCount} files with total size {TotalSize}, which exceeds maximum of {MaximumSize}. 
                Node signatures: 
                {Signatures}
                """,
                archivedFiles.Count,
                totalSize,
                MaximumBackupSize,
                string.Join(Environment.NewLine, nodeSignatures.Select(sig => $"  - {sig.Signature}: {sig.FileCount} files"))
            );

            throw new Exception($"Cannot backup files, total size is {totalSize}, which is larger than the maximum of {MaximumBackupSize}");
        }

        // PERFORMANCE: We deduplicate above with the HaveFile call.
        await _fileStore.BackupFiles(archivedFiles, deduplicate: false);

        // One reference per installation and hash, even for identical files.
        pinnedFileHashes.ExceptWith(GameBackedUpFile.FindByGameInstall(Connection.Db, installMetadataId)
            .Select(file => file.Hash));
        if (pinnedFileHashes.Count == 0) return;
        using var tx = Connection.BeginTransaction();
        foreach (var hash in pinnedFileHashes)
        {
            _ = new GameBackedUpFile.New(tx)
            {
                GameInstallId = installMetadataId,
                Hash = hash,
            };
        }
        await tx.Commit();
    }

    /// <summary>
    /// Reindex the state of the game, running a transaction if changes are found
    /// </summary>
    public async Task<GameInstallMetadata.ReadOnly> ReindexState(GameInstallation installation)
    {
        using var _ = await _lock.LockAsync();

        // Do not ingest staging files or an interrupted deployment as user changes.
        using var guard = new ApplyFiles(installation, Logger);
        var metadata = _gameRegistry.ForceGetMetadata(installation);
        using var tx = Connection.BeginTransaction();

        // Index the state
        var changed = await ReindexState(metadata, installation, tx);

        if (!metadata.Contains(Sdk.Games.GameInstallMetadata.InitialDiskStateTransaction))
        {
            // No initial state, so set this transaction as the initial state
            changed = true;
            tx.Add(metadata.Id, Sdk.Games.GameInstallMetadata.InitialDiskStateTransaction, EntityId.From(TxId.Tmp.Value));
        }

        if (changed)
        {
            tx.Add(metadata, Sdk.Games.GameInstallMetadata.LastScannedDiskStateTransactionId, EntityId.From(TxId.Tmp.Value));
            await tx.Commit();
        }

        return GameInstallMetadata.Load(Connection.Db, metadata);
    }

    private FrozenDictionary<GamePath, DiskStateEntry.ReadOnly> GetDiskState(GameInstallMetadata.ReadOnly gameInstallMetadata)
    {
        var entities = DiskStateEntry.FindByGame(gameInstallMetadata.Db, gameInstallMetadata);
        var result = new Dictionary<GamePath, DiskStateEntry.ReadOnly>(capacity: entities.Count);

        foreach (var entity in entities)
        {
            GamePath gamePath = entity.Path;
            ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(result, gamePath, out var isDuplicate);
            if (isDuplicate)
            {
                Logger.LogWarning("Duplicate path in disk state: `{Path}`", gamePath);
            }

            entry = entity;
        }

        return result.ToFrozenDictionary();
    }

    /// <summary>
    /// Reindex the state of the game
    /// </summary>
    private async Task<bool> ReindexState(GameInstallMetadata.ReadOnly metadata, GameInstallation installation, ITransaction tx)
    {
        // A disconnected drive must not become an empty local baseline.
        if (installation.LocatorResult.Locator is IManualGameFolders &&
            !installation.Locations.ToAbsolutePath(installation.Game.GetPrimaryFile(installation)).FileExists)
            throw new DirectoryNotFoundException(UiText.ManualGameUnavailable);
        var previousState = GetDiskState(metadata);

        var indexGameResult = await _gameLocationsService.IndexGame(
            installation: installation,
            previousDiskState: previousState,
            filter: GamePathFilter,
            cancellationToken: CancellationToken.None
        );

        foreach (var (gamePath, result) in indexGameResult.NewFiles)
        {
            _ = new DiskStateEntry.New(tx, tx.TempId(DiskStateEntry.EntryPartition))
            {
                Path = gamePath.ToGamePathParentTuple(metadata.Id),
                Hash = result.Hash,
                Size = result.Size,
                LastModified = result.LastModified,
                GameId = metadata.Id,
            };
        }

        foreach (var (gamePath, result) in indexGameResult.ModifiedFiles)
        {
            var didFind = previousState.TryGetValue(gamePath, out var previousDiskStateEntry);
            Debug.Assert(didFind, "modified file should be in previous state");

            tx.Add(previousDiskStateEntry.Id, DiskStateEntry.Size, result.Size);
            tx.Add(previousDiskStateEntry.Id, DiskStateEntry.Hash, result.Hash);
            tx.Add(previousDiskStateEntry.Id, DiskStateEntry.LastModified, result.LastModified);
        }

        foreach (var gamePath in indexGameResult.RemovedFiles)
        {
            var didFind = previousState.TryGetValue(gamePath, out var previousDiskStateEntry);
            Debug.Assert(didFind, "modified file should be in previous state");

            tx.Delete(previousDiskStateEntry.Id, recursive: false);
        }

        var hasChanged = indexGameResult.NewFiles.Count != 0 || indexGameResult.ModifiedFiles.Count != 0 || indexGameResult.RemovedFiles.Count != 0;
        if (!hasChanged) return false;

        RecordLocalChanges(tx, metadata, installation, indexGameResult);
        tx.Add(metadata.Id, GameInstallMetadata.LastScannedDiskStateTransaction, EntityId.From(TxId.Tmp.Value));
        return true;
    }

    public async ValueTask BuildProcessRun(Loadout.ReadOnly loadout, GameInstallMetadata.ReadOnly state, CancellationToken cancellationToken)
    {
        var diskStateEntries = DiskStateEntry.FindByGame(state.Db, state);
        var tree = BuildSyncTree(DiskStateToPathPartPair(diskStateEntries), DiskStateToPathPartPair(diskStateEntries), loadout);
        ProcessSyncTree(tree);
        await RunActions(tree, loadout);
    }

    /// <inheritdoc />
    public virtual bool IsIgnoredBackupPath(GamePath path) => false;

    /// <summary>
    /// Whether to ignore the file at the given path when indexing.
    /// </summary>
    /// <remarks>
    /// Files ignored by this method will not be included in the sync tree. Prefer not including
    /// the path in the first place instead of using this method.
    /// </remarks>
    protected virtual IGamePathFilter GamePathFilter { get; } = Synchronizers.GamePathFilters.Empty;

    /// <summary>
    /// Gets a set of files intrinsic to this game. Such as mod order files, preference files, etc.
    /// These files will not be backed up and will not be included in the loadout directly. Instead, they are
    /// generated at sync time by calling the implementations of the files themselves. 
    /// </summary>
    public virtual Dictionary<GamePath, IIntrinsicFile> IntrinsicFiles(Loadout.ReadOnly loadout)
    {
        return new();
    }

    public async Task ResetToOriginalGameState(GameInstallation installation, LocatorId[] locatorIds)
    {
        var metadata = await ReindexState(installation);

        var diskStateEntries = DiskStateEntry.FindByGame(metadata.Db, metadata);

        List<PathPartPair> diskState = [];

        foreach (var diskFile in diskStateEntries)
        {
            diskState.Add(new PathPartPair(diskFile.Path, new SyncNodePart
            {
                EntityId = diskFile.Id,
                Hash = diskFile.Hash,
                Size = diskFile.Size,
                LastModifiedTicks = diskFile.LastModified.UtcTicks,
            }));
        }

        Dictionary<GamePath, SyncNode> desiredState = new();

        foreach (var gameFile in _fileHashService.GetGameFiles((installation.LocatorResult.Store, locatorIds)))
        {
            var part = new SyncNodePart
            {
                Hash = gameFile.Hash,
                Size = gameFile.Size,
                LastModifiedTicks = 0,
            };
            var syncNode = new SyncNode
            {
                Loadout = part,
                SourceItemType = LoadoutSourceItemType.Game,
            };
            desiredState.Add(gameFile.Path, syncNode);
        }

        if (desiredState.Count == 0)
        {
            if (!metadata.Contains(GameInstallMetadata.InitialDiskStateTransactionId))
                throw new InvalidOperationException("Missing initial game state");
            foreach (var (path, part) in LocalGameFiles(metadata))
                desiredState.Add(path, GameFile(part));
        }

        RestoreOriginalConfigurations(metadata, desiredState);

        // Merge the states into a tree. Passing in the current state as the current and previous state. 
        // This fakes the synchronizer into thinking that there are no changes on disk and we only want to do a
        // hard reset to the desired state.
        MergeStates(diskState, diskState, desiredState);

        // Process the tree
        ProcessSyncTree(desiredState);

        // Run the groupings
        await RunActions(desiredState, installation);
    }
}

#endregion
