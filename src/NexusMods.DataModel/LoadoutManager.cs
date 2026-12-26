using NexusMods.Sdk.Localization;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Sorting;
using NexusMods.Abstractions.Loadouts.Extensions;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.DataModel.Sorting;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.DatomIterators;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.MnemonicDB.Abstractions.Internals;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.MnemonicDB.Abstractions.ValueSerializers;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.DataModel;

internal partial class LoadoutManager : ILoadoutManager, IStagedRemoval
{
    private readonly ILogger _logger;
    private readonly IServiceProvider _serviceProvider;
    private readonly IJobMonitor _jobMonitor;
    private readonly IFileHashesService _fileHashesService;
    private readonly IConnection _connection;
    private readonly ISynchronizerService _synchronizerService;
    private readonly IGarbageCollectorRunner _garbageCollectorRunner;
    private readonly IGameRegistry _gameRegistry;

    public LoadoutManager(IServiceProvider serviceProvider)
    {
        _logger = serviceProvider.GetRequiredService<ILogger<LoadoutManager>>();
        _serviceProvider = serviceProvider;
        _jobMonitor = serviceProvider.GetRequiredService<IJobMonitor>();
        _fileHashesService = serviceProvider.GetRequiredService<IFileHashesService>();
        _connection = serviceProvider.GetRequiredService<IConnection>();
        _synchronizerService = serviceProvider.GetRequiredService<ISynchronizerService>();
        _garbageCollectorRunner = serviceProvider.GetRequiredService<IGarbageCollectorRunner>();
        _gameRegistry = serviceProvider.GetRequiredService<IGameRegistry>();
    }

    public async ValueTask<GameInstallMetadata.ReadOnly> ManageInstallation(GameInstallation installation)
    {
        _serviceProvider.RequireWritable(installation);
        if (!_gameRegistry.TryGetMetadata(installation, out var metadata))
        {
            using var metadataTx = _connection.BeginTransaction();
            var newMetadata = new GameInstallMetadata.New(metadataTx)
            {
                Store = installation.LocatorResult.Store,
                Path = installation.Locations[LocationId.Game].Path.ToString(),
                GameId = installation.Game.NexusModsGameId.Value,
                Name = installation.Game.DisplayName,
            };

            var metadataResult = await metadataTx.Commit();
            metadata = metadataResult.Remap(newMetadata);
        }

        return metadata;
    }

    public IJobTask<CreateLoadoutJob, Loadout.ReadOnly> CreateLoadout(GameInstallation installation, string? suggestedName = null)
    {
        _serviceProvider.RequireWritable(installation);
        return _jobMonitor.Begin(new CreateLoadoutJob(installation), async ctx =>
        {
            // Prime the hash database to make sure it's loaded
            await _fileHashesService.GetFileHashesDb();

            var metadata = await ManageInstallation(installation);
            var shortName = GetNewShortName(_connection.Db, metadata);

            using var tx = _connection.BeginTransaction();
            tx.ProtectInstallation(metadata.Db, metadata.GameInstallMetadataId);

            List<LocatorId> locatorIds = [];
            {
                var metadataLocatorIds = installation.LocatorResult.LocatorIds;
                var distinctLocatorIds = metadataLocatorIds.Distinct().ToArray();

                if (distinctLocatorIds.Length != metadataLocatorIds.Length)
                {
                    _logger.LogWarning("Duplicate locator ids `{LocatorIds}` found in LocatorResultMetadata for {Game} when creating new loadout", metadataLocatorIds, installation.Game.DisplayName);
                }

                locatorIds.AddRange(distinctLocatorIds);
            }

            if (!_fileHashesService.TryGetVanityVersion((installation.LocatorResult.Store, locatorIds.ToArray()), out var version))
                _logger.LogWarning("Unable to find game version for {Game}", installation.Game.DisplayName);

            var loadout = new Loadout.New(tx)
            {
                Name = suggestedName ?? UiText.ProfilePrefix + shortName,
                ShortName = shortName,
                InstallationId = metadata,
                Revision = 0,
                LoadoutKind = LoadoutKind.Default,
                LocatorIds = locatorIds,
                GameVersion = version,
            };

            // Create the user's default collection
            _ = new CollectionGroup.New(tx, out var userCollectionId)
            {
                IsReadOnly = false,
                LoadoutItemGroup = new LoadoutItemGroup.New(tx, userCollectionId)
                {
                    IsGroup = true,
                    LoadoutItem = new LoadoutItem.New(tx, userCollectionId)
                    {
                        Name = UiText.MyMods,
                        LoadoutId = loadout,
                    },
                },
            };

            var result = await tx.Commit();
            var remappedLoadout = result.Remap(loadout);

            // If there is no currently synced loadout, then we can ingest the game folder
            if (!GameInstallMetadata.LastSyncedLoadout.TryGetValue(remappedLoadout.Installation, out var lastSyncedLoadoutId))
            {
                await _synchronizerService.Synchronize(remappedLoadout.LoadoutId);
                remappedLoadout = remappedLoadout.Rebase();
            }
            else
            {
                // check if the last synced loadout is valid (can apparently happen if the user unmanaged the game and manages it again)
                var lastSyncedLoadout = Loadout.Load(remappedLoadout.Db, lastSyncedLoadoutId);
                if (!lastSyncedLoadout.IsValid())
                {
                    await _synchronizerService.Synchronize(remappedLoadout.LoadoutId);
                    remappedLoadout = remappedLoadout.Rebase();
                }
            }

            return remappedLoadout;
        });
    }

    private static string GetNewShortName(IDb db, GameInstallMetadataId installationId)
    {
        var existingShortNames = Loadout.All(db)
            .Where(l => l.IsVisible() && l.InstallationId == installationId)
            .Select(l => l.ShortName)
            .ToArray();

        var result = LoadoutNameProvider.GetNewShortName(existingShortNames);
        return result;
    }

    // Include only orders belonging to the copied profile or collection. Copying a collection
    // must not create another profile-level order or keep a reference to the old collection.
    private static void IncludeSortOrders(IDb db, LoadoutId loadoutId, ITransaction tx, Dictionary<EntityId, EntityId> remap)
    {
        foreach (var order in SortOrder.FindByLoadout(db, loadoutId))
        {
            var parent = order.ParentEntity;
            var owner = parent.Match(static id => id.Value, static id => id.Value);
            if (!remap.TryGetValue(owner, out var newOwner)) continue;

            var newOrder = tx.TempId();
            remap.Add(order.Id, newOrder);
            if (parent.IsT1) tx.Add(newOrder, SortOrder.OwnerCollection, newOwner);
            foreach (var item in SortOrderItem.FindByParentSortOrder(db, order.Id))
                remap.Add(item.Id, tx.TempId());
        }
    }

    public async ValueTask<Loadout.ReadOnly> CopyLoadout(LoadoutId loadoutId, CancellationToken cancellationToken = default, string? suggestedName = null, bool asCheckpoint = false)
    {
        _serviceProvider.RequireWritable(Loadout.Load(_connection.Db, loadoutId));
        using var tx = _connection.BeginTransaction();
        var id = StageCopy(tx, _connection.Db, loadoutId, cancellationToken, suggestedName, asCheckpoint);
        var result = await tx.Commit();
        return Loadout.Load(result.Db, result[id]);
    }

    private EntityId StageCopy(ITransaction tx, IDb baseDb, LoadoutId loadoutId, CancellationToken cancellationToken,
        string? suggestedName, bool asCheckpoint, LayoutChanges? changes = null)
    {
        var loadout = Loadout.Load(baseDb, loadoutId);
        tx.ProtectProfile(baseDb, loadoutId);
        cancellationToken.ThrowIfCancellationRequested();
        if (loadout.LoadoutKind is not (LoadoutKind.Default or LoadoutKind.Checkpoint))
            throw new InvalidOperationException("Only regular profiles and checkpoints can be copied.");

        // Temp space for datom values
        Memory<byte> buffer = GC.AllocateUninitializedArray<byte>(length: 32);

        // Cache some attribute ids
        var cache = baseDb.AttributeCache;
        var nameId = cache.GetAttributeId(Loadout.Name.Id);
        var shortNameId = cache.GetAttributeId(Loadout.ShortName.Id);

        var lastAppliedId = cache.GetAttributeId(Loadout.LastAppliedDateTime.Id);
        var kindId = cache.GetAttributeId(Loadout.LoadoutKind.Id);

        // Create a mapping of old entity ids to new (temp) entity ids
        Dictionary<EntityId, EntityId> entityIdList = new();
        var remapFn = RemapFn;

        // Add the loadout
        var newLoadoutId = tx.TempId();
        entityIdList[loadout.Id] = newLoadoutId;

        // And each item
        foreach (var item in LoadoutItem.FindByLoadout(loadout.Db, loadout))
        {
            entityIdList[item.Id] = tx.TempId();
        }

        // Priorities are separate entities, not LoadoutItems. Clone them in the same
        // transaction so both the loadout and group references are remapped.
        foreach (var rule in LoadoutItemGroupPriority.FindByLoadout(baseDb, loadout))
        {
            if (entityIdList.ContainsKey(rule.TargetId)) entityIdList.TryAdd(rule.Id, tx.TempId());
        }

        IncludeSortOrders(baseDb, loadout.LoadoutId, tx, entityIdList);
        var legacyParent = cache.GetAttributeId(SortOrder.LegacyParent.Id);
        var ownerCollection = cache.GetAttributeId(SortOrder.OwnerCollection.Id);
        var originKey = cache.GetAttributeId(UpdateDocument.Key.Id);
        var originPayload = cache.GetAttributeId(UpdateDocument.Payload.Id);
        var disabledId = cache.GetAttributeId(LoadoutItem.Disabled.Id);
        var priorityId = cache.GetAttributeId(LoadoutItemGroupPriority.Priority.Id);
        var sortIndexId = cache.GetAttributeId(SortOrderItem.SortIndex.Id);
        foreach (var (oldId, newId) in entityIdList)
        {
            // Get the original entity
            var entity = baseDb.Get(oldId);

            foreach (var datom in entity)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (datom.A == nameId || datom.A == shortNameId || datom.A == lastAppliedId || datom.A == kindId ||
                    datom.A == legacyParent || datom.A == ownerCollection ||
                    ((datom.A == originKey || datom.A == originPayload) &&
                     !CollectionInstallState.ShouldCopy(baseDb, oldId))) continue;
                if (changes != null &&
                    (datom.A == disabledId && changes.Disabled.ContainsKey(oldId) ||
                     datom.A == priorityId && changes.Priorities.ContainsKey(oldId) ||
                     datom.A == sortIndexId && changes.SortIndices.ContainsKey(oldId))) continue;

                if (buffer.Length < datom.ValueSpan.Length)
                    buffer = GC.AllocateUninitializedArray<byte>(datom.ValueSpan.Length);

                datom.ValueSpan.CopyTo(buffer.Span);

                var prefix = new KeyPrefix(newId, datom.A, TxId.Tmp, isRetract: false, datom.Prefix.ValueTag);
                var newDatom = new Datom(prefix, buffer[..datom.ValueSpan.Length]);

                datom.Prefix.ValueTag.Remap(buffer[..datom.ValueSpan.Length].Span, remapFn);

                tx.Add(newDatom);
            }
        }

        if (changes != null)
        {
            foreach (var (id, disabled) in changes.Disabled)
                if (disabled) tx.Add(entityIdList[id], LoadoutItem.Disabled, Null.Instance);
            foreach (var (id, priority) in changes.Priorities)
                tx.Add(entityIdList[id], LoadoutItemGroupPriority.Priority, priority);
            foreach (var (id, index) in changes.SortIndices)
                tx.Add(entityIdList[id], SortOrderItem.SortIndex, index);
        }

        // NOTE(erri120): using latest DB to prevent duplicate short names
        var newShortName = asCheckpoint ? "-" : GetNewShortName(_connection.Db, loadout.InstallationId);
        var newName = string.IsNullOrWhiteSpace(suggestedName) ? UiText.ProfilePrefix + newShortName : suggestedName.Trim();
        cancellationToken.ThrowIfCancellationRequested();
        tx.Add(newLoadoutId, Loadout.LoadoutKind, asCheckpoint ? LoadoutKind.Checkpoint : LoadoutKind.Default);

        tx.Add(newLoadoutId, Loadout.Name, newName);
        tx.Add(newLoadoutId, Loadout.ShortName, newShortName);

        return newLoadoutId;

        // Local function to remap entity ids in the format Attribute.Remap wants
        EntityId RemapFn(EntityId entityId)
        {
            return entityIdList.GetValueOrDefault(entityId, entityId);
        }
    }

    public async ValueTask DeleteLoadout(LoadoutId loadoutId, GarbageCollectorRunMode gcRunMode = GarbageCollectorRunMode.DoNotRun, bool deactivateIfActive = true, CancellationToken cancellationToken = default)
    {
        var original = Loadout.Load(_connection.Db, loadoutId);
        if (!original.IsValid()) throw new KeyNotFoundException("This profile does not exist.");
        _serviceProvider.RequireWritable(original);

        {
            using var tx1 = _connection.BeginTransaction();
            tx1.ProtectProfile(original.Db, loadoutId);
            tx1.Add(loadoutId, Loadout.LoadoutKind, LoadoutKind.Deleted);
            await tx1.Commit();
        }

        var loadout = Loadout.Load(_connection.Db, loadoutId);
        Debug.Assert(!loadout.IsVisible(), "loadout shouldn't be visible anymore");

        var metadata = GameInstallMetadata.Load(_connection.Db, loadout.InstallationId);
        if (deactivateIfActive && GameInstallMetadata.LastSyncedLoadout.TryGetValue(metadata, out var lastAppliedLoadout) && lastAppliedLoadout == loadoutId.Value)
        {
            await DeactivateCurrentLoadout(loadout.InstallationInstance, cancellationToken: cancellationToken);
        }

        using var tx = _connection.BeginTransaction();

        tx.ProtectProfile(loadout.Db, loadoutId);
        tx.Delete(loadoutId, recursive: false);
        foreach (var item in LoadoutItem.FindByLoadout(loadout.Db, loadout))
        {
            tx.Delete(item.Id, recursive: false);
        }

        foreach (var order in SortOrder.FindByLoadout(loadout.Db, loadout))
        {
            foreach (var item in SortOrderItem.FindByParentSortOrder(loadout.Db, order.Id))
                tx.Delete(item.Id, recursive: false);
            tx.Delete(order.Id, recursive: false);
        }

        foreach (var priorityEntity in LoadoutItemGroupPriority.FindByLoadout(loadout.Db, loadout))
        {
            tx.Delete(priorityEntity, recursive: false);
        }

        await tx.Commit();

        // Execute the garbage collector
        await _garbageCollectorRunner.RunWithMode(gcRunMode);
    }

    public async ValueTask ActivateLoadout(LoadoutId loadoutId, CancellationToken cancellationToken = default)
    {
        var loadout = Loadout.Load(_connection.Db, loadoutId);
        _serviceProvider.RequireWritable(loadout);
        var synchronizer = loadout.InstallationInstance.GetGame().Synchronizer;

        var state = await synchronizer.ReindexState(loadout.InstallationInstance);
        await synchronizer.BuildProcessRun(loadout, state, cancellationToken);
    }

    public async ValueTask DeactivateCurrentLoadout(GameInstallation installation, CancellationToken cancellationToken = default)
    {
        _serviceProvider.RequireWritable(installation);
        var metadata = _gameRegistry.ForceGetMetadata(installation);
        var synchronizer = installation.GetGame().Synchronizer;

        if (!metadata.Contains(GameInstallMetadata.LastSyncedLoadout)) return;

        // Synchronize the last applied loadout, so we don't lose any changes
        await synchronizer.Synchronize(Loadout.Load(_connection.Db, metadata.LastSyncedLoadout));

        var metadataLocatorIds = installation.LocatorResult.LocatorIds;
        var locatorIds = metadataLocatorIds.Distinct().ToArray();

        if (locatorIds.Length != metadataLocatorIds.Length)
        {
            _logger.LogWarning("Duplicate locator ids `{LocatorIds}` found in LocatorResultMetadata for {Game} when deactivating loadout", metadataLocatorIds, installation.Game.DisplayName);
        }

        await synchronizer.ResetToOriginalGameState(installation, locatorIds);
    }

    public Optional<LoadoutId> GetCurrentlyActiveLoadout(GameInstallation installation)
    {
        var metadata = _gameRegistry.ForceGetMetadata(installation);
        if (!GameInstallMetadata.LastSyncedLoadout.TryGetValue(metadata, out var lastAppliedLoadout))
            return Optional<LoadoutId>.None;
        return LoadoutId.From(lastAppliedLoadout);
    }

    public IJobTask<UnmanageGameJob, GameInstallation> UnManage(GameInstallation installation, bool runGc = true, bool cleanGameFolder = true, CancellationToken cancellationToken = default)
    {
        _serviceProvider.RequireWritable(installation);
        return _jobMonitor.Begin(new UnmanageGameJob(installation), async ctx =>
        {
            var metadata = _gameRegistry.ForceGetMetadata(installation);

            if (GetCurrentlyActiveLoadout(installation).HasValue && cleanGameFolder) await DeactivateCurrentLoadout(installation, cancellationToken: cancellationToken);
            await ctx.YieldAsync();

            {
                using var tx1 = _connection.BeginTransaction();
                tx1.ProtectInstallation(metadata.Db, metadata.GameInstallMetadataId);
                foreach (var loadout in Loadout.FindByInstallation(metadata.Db, metadata))
                {
                    tx1.ProtectProfile(metadata.Db, loadout.LoadoutId);
                    tx1.Add(loadout.Id, Loadout.LoadoutKind, LoadoutKind.Deleted);
                }

                var result = await tx1.Commit();

                metadata = GameInstallMetadata.Load(result.Db, metadata.Id);
                Debug.Assert(Loadout.FindByInstallation(metadata.Db, metadata).All(x => !x.IsVisible()), "all loadouts shouldn't be visible anymore");
            }

            foreach (var loadout in Loadout.FindByInstallation(metadata.Db, metadata))
            {
                _logger.LogInformation("Deleting loadout {Loadout} - {ShortName}", loadout.Name, loadout.ShortName);
                await ctx.YieldAsync();
                await DeleteLoadout(loadout, gcRunMode: GarbageCollectorRunMode.DoNotRun, deactivateIfActive: cleanGameFolder, cancellationToken: cancellationToken);
            }

            // Retract all `GameBakedUpFile` entries to allow for game file backups to be cleaned up from the FileStore
            using var tx = _connection.BeginTransaction();
            tx.ProtectInstallation(metadata.Db, metadata.GameInstallMetadataId);
            foreach (var file in GameBackedUpFile.All(_connection.Db))
            {
                if (file.GameInstallId.Value == metadata)
                    tx.Delete(file, recursive: false);
            }

            // Delete the last applied/scanned disk state data
            metadata = metadata.Rebase();

            foreach (var entry in DiskStateEntry.FindByGame(metadata.Db, metadata))
            {
                tx.Delete(entry, recursive: false);
            }

            foreach (var entry in LocalGameChange.FindByGame(metadata.Db, metadata))
                tx.Delete(entry, recursive: false);

            if (metadata.Contains(GameInstallMetadata.LastSyncedLoadoutId))
                tx.Retract(metadata, GameInstallMetadata.LastSyncedLoadoutId, metadata.LastSyncedLoadoutId.Value);
            if (metadata.Contains(GameInstallMetadata.LastSyncedLoadoutTransactionId))
                tx.Retract(metadata, GameInstallMetadata.LastSyncedLoadoutTransactionId, metadata.LastSyncedLoadoutTransactionId.Value);
            if (metadata.Contains(GameInstallMetadata.InitialDiskStateTransactionId))
                tx.Retract(metadata, GameInstallMetadata.InitialDiskStateTransactionId, metadata.InitialDiskStateTransactionId.Value);
            if (metadata.Contains(GameInstallMetadata.LastScannedDiskStateTransactionId))
                tx.Retract(metadata, GameInstallMetadata.LastScannedDiskStateTransactionId, metadata.LastScannedDiskStateTransactionId.Value);

            await tx.Commit();

            if (runGc) _garbageCollectorRunner.Run();
            return installation;
        });
    }

    public async Task<LoadoutItemGroup.ReadOnly> InstallItemWrapper(LoadoutId targetLoadout, Func<ITransaction, Task<LoadoutItemGroupId>> func)
    {
        var basis = _connection.Db;
        using var tx = _connection.BeginTransaction();
        tx.ProtectProfile(basis, targetLoadout);

        var groupId = await func(tx);
        tx.Add(new AddPriorityTxFunc(targetLoadout, groupId));

        var result = await tx.Commit();
        // The installer returns the temporary ID it allocated inside this transaction.
        // A later transaction must attach collection metadata to the committed group.
        return LoadoutItemGroup.Load(result.Db, result[groupId.Value]);
    }

    public async ValueTask<LoadoutItemGroupId> StageInstallAsync(ITransaction transaction, LibraryItem.ReadOnly libraryItem,
        LoadoutId loadout, LoadoutItemGroupId parent, string name, ILibraryItemInstaller? fallbackInstaller,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        cancellationToken.ThrowIfCancellationRequested();
        var job = InstallItem(libraryItem, loadout, transaction, addPriority: false, parent: parent,
            fallbackInstaller: fallbackInstaller, groupName: name);
        var result = await _jobMonitor.AwaitJobAsync(job, cancellationToken).ConfigureAwait(false);
        return result.GroupTxId;
    }

    public IJobTask<IInstallLoadoutItemJob, InstallLoadoutItemJobResult> InstallItem(
        LibraryItem.ReadOnly libraryItem,
        LoadoutId targetLoadout,
        Optional<LoadoutItemGroupId> parent = default,
        ILibraryItemInstaller? installer = null,
        ILibraryItemInstaller? fallbackInstaller = null)
    {
        return InstallItem(libraryItem, targetLoadout, inputTx: null, parent: parent, installer: installer, fallbackInstaller: fallbackInstaller);
    }

    private IJobTask<IInstallLoadoutItemJob, InstallLoadoutItemJobResult> InstallItem(
        LibraryItem.ReadOnly libraryItem,
        LoadoutId targetLoadout,
        ITransaction? inputTx,
        bool addPriority = true,
        Optional<LoadoutItemGroupId> parent = default,
        ILibraryItemInstaller? installer = null,
        ILibraryItemInstaller? fallbackInstaller = null,
        string? previousChoices = null,
        string? groupName = null)
    {
        var db = _connection.Db;
        var target = db.RequireWritableProfile(targetLoadout);
        db.RequireAvailableArchive(libraryItem.LibraryItemId);
        if (parent.HasValue) db.RequireWritableItem(parent.Value.Value, targetLoadout);
        var local = LocalFile.Load(db, libraryItem.Id);
        if (local.IsValid() && local.TargetGame.HasValue && local.TargetGame.Value != target.Game.GameId)
            throw new InvalidOperationException(UiText.LocalFileWrongGame);

        var mainTransaction = inputTx is null ? _connection.BeginTransaction() : null;
        var tx = inputTx ?? mainTransaction!;
        tx.ProtectProfile(db, targetLoadout);
        tx.ProtectAvailableArchive(db, libraryItem.LibraryItemId);
        if (parent.HasValue) tx.ProtectItem(db, parent.Value.Value, targetLoadout);

        var job = InstallLoadoutItemJob.Create(_serviceProvider, libraryItem, targetLoadout, tx, groupId: parent, installer: installer, fallbackInstaller: fallbackInstaller, previousChoices: previousChoices, groupName: groupName);
        return _jobMonitor.Begin(job, async context =>
        {
            var result = await job.StartAsync(context);
            var targetId = result.GroupTxId;
            if (addPriority) tx.Add(new AddPriorityTxFunc(targetLoadout, targetId));

            if (mainTransaction is null) return new InstallLoadoutItemJobResult(null, targetId);

            var commitResult = await mainTransaction.Commit();
            var remapped = commitResult[targetId];
            mainTransaction.Dispose();

            return new InstallLoadoutItemJobResult(LoadoutItemGroup.Load(commitResult.Db, remapped), LoadoutItemGroupId.From(0));
        });
    }

    public async ValueTask RemoveItems(LoadoutItemGroupId[] groupIds)
    {
        using var tx = _connection.BeginTransaction();
        StageRemoval(tx, _connection.Db, groupIds);
        await tx.Commit();
    }

    void IStagedRemoval.StageRemoval(ITransaction tx, IDb db, LoadoutItemGroupId[] groupIds) =>
        StageRemoval(tx, db, groupIds);

    private static void StageRemoval(ITransaction tx, IDb db, LoadoutItemGroupId[] groupIds)
    {
        var loadouts = new Dictionary<LoadoutId, List<LoadoutItemGroupId>>();

        foreach (var groupId in groupIds)
        {
            var group = LoadoutItemGroup.Load(db, groupId);
            if (!group.IsValid()) continue;

            tx.ProtectSubtree(db, group.Id);
            tx.Delete(groupId, recursive: true);

            var priorities = LoadoutItemGroupPriority.FindByTarget(db, groupId);
            foreach (var priority in priorities)
            {
                tx.Delete(priority.Id, recursive: false);
            }

            var loadoutId = group.AsLoadoutItem().LoadoutId;
            if (!loadouts.TryGetValue(loadoutId, out var list))
            {
                list = new List<LoadoutItemGroupId>(capacity: groupIds.Length);
                loadouts[loadoutId] = list;
            }

            list.Add(groupId);
        }

        foreach (var kv in loadouts)
        {
            tx.Add(new RebalancePrioritiesTxFunc(kv.Key, kv.Value.Select(x => x.Value).ToArray()));
        }
    }

    public async ValueTask RemoveCollection(CollectionGroupId collection)
    {
        var db = _connection.Db;
        db.RequireWritableItem(collection.Value);
        using var tx = _connection.BeginTransaction();

        tx.ProtectSubtree(db, collection.Value);
        tx.Add(new RequireRemovableCollection(collection));
        tx.Delete(collection, recursive: true);
        var groupIds = LoadoutItem.FindByParent(db, collection).OfTypeLoadoutItemGroup().Select(x => x.LoadoutItemGroupId).ToArray();
        StageRemoval(tx, db, groupIds);

        await tx.Commit();
    }

    public async ValueTask<CollectionGroup.ReadOnly> CloneCollection(CollectionGroupId collectionId)
    {
        Span<byte> refScratch = stackalloc byte[8];
        using var writer = new PooledMemoryBufferWriter();

        var basisDb = _connection.Db;
        basisDb.RequireWritableItem(collectionId.Value);

        Dictionary<EntityId, EntityId> remappedIds = new();
        var query = _connection.Query<EntityId>($"""
                                          WITH RECURSIVE ChildLoadoutItems (Id) AS 
                                          (SELECT {collectionId.Value} 
                                          UNION
                                          SELECT Id FROM mdb_LoadoutItem(Db=>{basisDb})
                                          WHERE Parent in (SELECT Id FROM ChildLoadoutItems))
                                          SELECT DISTINCT Id FROM ChildLoadoutItems
                                          """);
        using var tx = _connection.BeginTransaction();
        tx.ProtectSubtree(basisDb, collectionId.Value);
        foreach (var itemId in query)
        {
            remappedIds.TryAdd(itemId, tx.TempId());
        }

        var loadoutId = CollectionGroup.Load(basisDb, collectionId).AsLoadoutItemGroup().AsLoadoutItem().LoadoutId;
        IncludeSortOrders(basisDb, loadoutId, tx, remappedIds);
        var cache = basisDb.AttributeCache;
        var legacyParent = cache.GetAttributeId(SortOrder.LegacyParent.Id);
        var ownerCollection = cache.GetAttributeId(SortOrder.OwnerCollection.Id);
        foreach (var (oldId, newId) in remappedIds)
        {
            var entity = basisDb.Get(oldId);
            foreach (var datom in entity)
            {
                if (datom.A == legacyParent || datom.A == ownerCollection) continue;
                // Remap the value part of references
                if (datom.Prefix.ValueTag == ValueTag.Reference)
                {
                    var oldRef = EntityId.From(UInt64Serializer.Read(datom.ValueSpan));
                    if (!remappedIds.TryGetValue(oldRef, out var newRef))
                    {
                        tx.Add(newId, datom.A, datom.Prefix.ValueTag, datom.ValueSpan);
                        continue;
                    }
                    MemoryMarshal.Write(refScratch, newRef);
                    tx.Add(newId, datom.A, datom.Prefix.ValueTag, refScratch);
                }
                // It's rare, but the Ref,UShort/String tuple type may include a ref that needs to be remapped
                else if (datom.Prefix.ValueTag == ValueTag.Tuple3_Ref_UShort_Utf8I)
                {
                    var (r, s, str) = Tuple3_Ref_UShort_Utf8I_Serializer.Read(datom.ValueSpan);
                    if (!remappedIds.TryGetValue(r, out var newR))
                    {
                        tx.Add(newId, datom.A, datom.Prefix.ValueTag, datom.ValueSpan);
                        continue;
                    }
                    writer.Reset();
                    var newTuple = (newR, s, str);
                    Tuple3_Ref_UShort_Utf8I_Serializer.Write(newTuple, writer);
                    tx.Add(newId, datom.A, datom.Prefix.ValueTag, writer.GetWrittenSpan());
                }
                // Otherwise just remap the E value
                else
                {
                    tx.Add(newId, datom.A, datom.Prefix.ValueTag, datom.ValueSpan);
                }
            }
        }

        var nextPriority = GetNextPriority(loadoutId, _connection.Db);
        var oldPriorities = LoadoutItemGroupPriority.FindByLoadout(basisDb, loadoutId)
            .Where(priority => LoadoutItem.Parent.TryGetValue(priority.Target.AsLoadoutItem(), out var id) && id == collectionId.Value)
            .OrderBy(x => x.Priority)
            .ToArray();

        for (uint i = 0; i < oldPriorities.Length; i++)
        {
            var oldPriority = oldPriorities[i];
            _ = new LoadoutItemGroupPriority.New(tx)
            {
                LoadoutId = loadoutId,
                Priority = ConflictPriority.From(nextPriority.Value + i),
                TargetId = remappedIds[oldPriority.TargetId],
            };
        }

        tx.Add(new RebalancePrioritiesTxFunc(loadoutId, toSkip: []));

        var result = await tx.Commit();
        return CollectionGroup.Load(result.Db, result[remappedIds[collectionId]]);
    }

    public ValueTask ReplaceItems(LoadoutId loadoutId, LoadoutItemGroupId[] groupsToRemove, LibraryItem.ReadOnly libraryItemToInstall)
    {
        var db = _connection.Db;
        if (groupsToRemove.Length == 0) throw new InvalidOperationException("No replacements");
        var changes = groupsToRemove.Distinct().Select(id =>
        {
            var existing = LibraryLinkedLoadoutItem.Load(db, id);
            if (!existing.IsValid()) throw new InvalidOperationException("Missing library link");
            return new LoadoutReplacement(loadoutId, id, existing.LibraryItemId, libraryItemToInstall.LibraryItemId);
        }).ToArray();
        return ReplaceBatch(changes, confirmedDb: db);
    }

    public async ValueTask ReplaceBatch(IReadOnlyList<LoadoutReplacement> changes, bool createCheckpoints = false,
        CancellationToken cancellationToken = default, IDb? confirmedDb = null, ReplacementOptions? options = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var batch = changes.ToArray();
        if (batch.Length == 0) return;
        if (batch.DistinctBy(x => x.Group).Count() != batch.Length ||
            batch.Select(x => x.Source).Intersect(batch.Select(x => x.Replacement)).Any())
            throw new InvalidOperationException("Duplicate or overlapping updates");

        var db = confirmedDb ?? _connection.Db;
        foreach (var profileId in batch.Select(x => x.Profile).Distinct())
        {
            _serviceProvider.RequireWritable(Loadout.Load(db, profileId));
            if (confirmedDb is not null) _serviceProvider.RequireWritable(Loadout.Load(_connection.Db, profileId));
        }

        using var tx = _connection.BeginTransaction();
        foreach (var change in batch)
        {
            tx.ProtectSubtree(db, change.Group.Value, change.Profile);
            tx.ProtectArchive(db, change.Source);
            tx.ProtectArchive(db, change.Replacement);
        }
        var timestamp = DateTime.Now;
        foreach (var profile in batch.GroupBy(x => x.Profile))
        {
            var target = Loadout.Load(db, profile.Key);
            if (!target.IsValid() || target.LoadoutKind != LoadoutKind.Default)
                throw new InvalidOperationException("Cannot update an unavailable or immutable profile");
            if (createCheckpoints)
                StageCopy(tx, db, profile.Key, cancellationToken,
                    $"{UiText.VBeforeUpdate} · {target.Name} · {timestamp:g}", asCheckpoint: true);

            var offset = 0u;
            foreach (var change in profile)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var group = LoadoutItemGroup.Load(db, change.Group);
                var replacement = LibraryItem.Load(db, change.Replacement);
                if (!group.IsValid() || !replacement.IsValid()) throw new InvalidOperationException("Missing update data");
                var item = group.AsLoadoutItem();
                if (item.LoadoutId != change.Profile || !item.HasParent() ||
                    !item.Parent.TryGetAsCollectionGroup(out var owner) || owner.IsReadOnly ||
                    !LibraryLinkedLoadoutItem.LibraryItem.TryGetValue(item, out var old) || old != change.Source.Value ||
                    LibraryLinkedLoadoutItem.FindByLibraryItem(db, change.Replacement).Any(x =>
                        x.AsLoadoutItem().LoadoutId == change.Profile && x.AsLoadoutItem().HasParent() &&
                        x.AsLoadoutItem().ParentId == item.ParentId))
                    throw new InvalidOperationException("Locked, stale or duplicate installation");

                var priorities = LoadoutItemGroupPriority.FindByTarget(db, change.Group).ToArray();
                var priority = priorities.Length != 0 ? priorities[0].Priority :
                    ConflictPriority.From(checked(GetNextPriority(change.Profile, db).Value + offset++));
                EntityId newId;
                if (options?.RestoreFrom is { } previous)
                {
                    newId = RestoreGroup(tx, previous, change, item.ParentId, cancellationToken);
                }
                else
                {
                    var job = InstallItem(replacement, change.Profile, inputTx: tx, addPriority: false,
                        parent: item.Parent.LoadoutItemGroupId,
                        previousChoices: options?.RepeatChoices == true && group.InstallerChoices.HasValue ? group.InstallerChoices.Value : null);
                    using var cancel = cancellationToken.Register(() => _jobMonitor.Cancel(job));
                    var installed = await job;
                    cancellationToken.ThrowIfCancellationRequested();
                    newId = installed.GroupTxId;
                    if (options?.UpdateStamp is { } stamp) tx.Add(newId, LoadoutItemGroup.UpdateStamp, stamp);
                }
                if (item.Contains(LoadoutItem.Disabled)) tx.Add(newId, LoadoutItem.Disabled, Null.Instance);

                foreach (var oldPriority in priorities) tx.Delete(oldPriority.Id, recursive: false);
                tx.Delete(group.Id, recursive: true);
                _ = new LoadoutItemGroupPriority.New(tx)
                {
                    LoadoutId = change.Profile,
                    TargetId = newId,
                    Priority = priority,
                };
            }
        }

        // The installers may display dialogs. Revalidate links and user edits at the actual commit.
        options?.StageRecords?.Invoke(tx);
        tx.Add(new RequireUnchangedInstallation(db, batch, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        await tx.Commit();
    }

    private static LoadoutId ProtectPriorities(ITransaction tx, IDb db, IEnumerable<LoadoutItemGroupPriorityId> ids)
    {
        var selected = ids.Distinct().Select(id => LoadoutItemGroupPriority.Load(db, id)).ToArray();
        if (selected.Length == 0 || !selected[0].IsValid()) throw new InvalidOperationException(UiText.GameChangesUnavailable);
        var profile = selected[0].LoadoutId;
        tx.ProtectProfile(db, profile);
        var pairs = selected.Select(row =>
        {
            if (!row.IsValid() || row.LoadoutId != profile) throw new InvalidOperationException(UiText.GameChangesUnavailable);
            db.RequireWritableItem(row.TargetId.Value, profile);
            return (row.LoadoutItemGroupPriorityId, row.TargetId);
        }).ToArray();
        tx.Add(new RequirePriorities(profile, pairs));
        return profile;
    }

    private sealed class RequirePriorities(LoadoutId profile,
        (LoadoutItemGroupPriorityId Id, LoadoutItemGroupId Target)[] requested) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            foreach (var (id, target) in requested)
            {
                var row = LoadoutItemGroupPriority.Load(basis, id);
                if (!row.IsValid() || row.LoadoutId != profile || row.TargetId != target)
                    throw new InvalidOperationException(UiText.GameChangesUnavailable);
                basis.RequireWritableItem(target.Value, profile);
            }
        }
    }

    public async ValueTask ResolveFileConflicts(LoadoutItemGroupPriorityId[] winnerIds, LoadoutItemGroupPriorityId loserId)
    {
        var db = _connection.Db;
        using var tx = _connection.BeginTransaction();
        var winners = winnerIds.ToArray();
        var profile = ProtectPriorities(tx, db, winners.Append(loserId));
        tx.Add(new ResolveFileConflictsTxFunc(
            loadoutId: profile,
            winnerIds: winners,
            loserId: loserId
        ));

        await tx.Commit();
    }

    public async ValueTask ApplyCollectionDownloadRules(NexusCollectionLoadoutGroupId collectionId)
    {
        var original = _connection.Db.RequireWritableItem(collectionId.Value);
        var items = _connection.Query<EntityId>($"SELECT Id FROM MDB_NexusCollectionItemLoadoutGroup(Db => {_connection}) WHERE Parent = {collectionId.Value}").ToList();

        var rulesQuery = _connection.Query<(EntityId SourceId, EntityId OtherId, int RuleType)>(
            $"""
              SELECT Source, Other, RuleType FROM loadouts.CollectionRulesOnItems({_connection})
              WHERE Parent = {collectionId.Value};
              """
        );

        var rules = rulesQuery
            .GroupBy(tuple => tuple.SourceId, tuple => (tuple.OtherId, tuple.RuleType))
            .ToFrozenDictionary(group => group.Key, group => group.ToArray());

        var sortedItems = new Sorter().Sort(
            items: items,
            idSelector: static x => x,
            ruleFn: id =>
            {
                if (!rules.TryGetValue(id, out var itemRules)) return [];
                return itemRules.Select(ISortRule<EntityId, EntityId> (rule) => (CollectionDownloadRuleType)rule.RuleType switch
                {
                    CollectionDownloadRuleType.Before => new Before<EntityId, EntityId>() { Other = rule.OtherId },
                    CollectionDownloadRuleType.After => new After<EntityId, EntityId>() { Other = rule.OtherId },
                    _ => throw new UnreachableException(),
                }).ToArray();
            }
        ).ToImmutableArray();

        using var tx = _connection.BeginTransaction();
        tx.ProtectSubtree(original.Db, collectionId.Value, original.LoadoutId);
        tx.Add(new ApplyCollectionRulesTxFunc(original.LoadoutId, sortedItems));
        await tx.Commit();
    }

    public async ValueTask LoseAllFileConflicts(LoadoutItemGroupPriorityId[] loserIds)
    {
        var db = _connection.Db;
        using var tx = _connection.BeginTransaction();
        var losers = loserIds.ToArray();
        var profile = ProtectPriorities(tx, db, losers);
        tx.Add(new ResolveFileConflictsTxFunc(
            loadoutId: profile,
            winnerIds: losers,
            loserId: Optional<LoadoutItemGroupPriorityId>.None
        ));

        await tx.Commit();
    }

    public ValueTask WinAllFileConflicts(LoadoutItemGroupPriorityId[] winnerIds)
    {
        var db = _connection.Db;
        var loadoutId = LoadoutItemGroupPriority.Load(db, winnerIds[0]).LoadoutId;
        var loser = OrderedPriorities(db, loadoutId).Last();

        return ResolveFileConflicts(winnerIds: winnerIds, loserId: loser.LoadoutItemGroupPriorityId);
    }
}
