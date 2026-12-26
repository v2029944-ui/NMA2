using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Downloads;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Library.Jobs;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Extensions;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Library;

/// <summary>
/// Implementation of <see cref="ILibraryService"/>.
/// </summary>
public sealed class LibraryService : ILibraryService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILoadoutManager _loadoutManager;
    private readonly IConnection _connection;
    private readonly IGarbageCollectorRunner _gcRunner;

    /// <summary>
    /// Constructor.
    /// </summary>
    public LibraryService(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
        _loadoutManager = serviceProvider.GetRequiredService<ILoadoutManager>();
        _connection = serviceProvider.GetRequiredService<IConnection>();
        _gcRunner = serviceProvider.GetRequiredService<IGarbageCollectorRunner>();
    }

    public IJobTask<IAddDownloadJob, LibraryFile.ReadOnly> AddDownload(IJobTask<IDownloadJob, AbsolutePath> downloadJob)
    {
        return AddDownloadJob.Create(_serviceProvider, downloadJob);
    }

    public IJobTask<IAddLocalFile, LocalFile.ReadOnly> AddLocalFile(AbsolutePath absolutePath, GameId? targetGame = null)
    {
        return AddLocalFileJob.Create(_serviceProvider, absolutePath, targetGame);
    }

    public IEnumerable<(Loadout.ReadOnly loadout, LibraryLinkedLoadoutItem.ReadOnly linkedItem)> LoadoutsWithLibraryItem(LibraryItem.ReadOnly libraryItem)
    {
        var dbToUse = _connection.Db;
        // Start with a backref.
        // We're making a small assumption here that number of loadouts will be fairly small.
        // That may not always be true, but I believe
        return LibraryLinkedLoadoutItem
            .FindByLibraryItem(dbToUse, libraryItem)
            .Select(x => (x.AsLoadoutItem().Loadout, x));
    }

    public IReadOnlyDictionary<Loadout.ReadOnly, IReadOnlyList<(LibraryItem.ReadOnly libraryItem, LibraryLinkedLoadoutItem.ReadOnly linkedItem)>> LoadoutsWithLibraryItems(IEnumerable<LibraryItem.ReadOnly> libraryItems)
    {
        var dbToUse = _connection.Db;
        var result = new Dictionary<Loadout.ReadOnly, List<(LibraryItem.ReadOnly, LibraryLinkedLoadoutItem.ReadOnly)>>();

        foreach (var libraryItem in libraryItems)
        {
            var linkedItems = LibraryLinkedLoadoutItem
                .FindByLibraryItem(dbToUse, libraryItem)
                .ToArray();

            foreach (var linkedItem in linkedItems)
            {
                var loadout = linkedItem.AsLoadoutItem().Loadout;
                if (!result.TryGetValue(loadout, out var list))
                {
                    list = new List<(LibraryItem.ReadOnly, LibraryLinkedLoadoutItem.ReadOnly)>();
                    result[loadout] = list;
                }
                list.Add((libraryItem, linkedItem));
            }
        }

        return result.ToDictionary(
            kvp => kvp.Key,
            kvp => (IReadOnlyList<(LibraryItem.ReadOnly libraryItem, LibraryLinkedLoadoutItem.ReadOnly linkedItem)>)kvp.Value.AsReadOnly()
        );
    }

    public IEnumerable<(CollectionGroup.ReadOnly collection, LibraryLinkedLoadoutItem.ReadOnly linkedItem)> CollectionsWithLibraryItem(LibraryItem.ReadOnly libraryItem, bool excludeReadOnlyCollections = false)
    {
        var dbToUse = _connection.Db;

        // Find all linked loadout items for this library item
        var linkedItems = LibraryLinkedLoadoutItem.FindByLibraryItem(dbToUse, libraryItem);

        foreach (var linkedItem in linkedItems)
        {
            // Walk up the parent chain to find the nearest collection group
            foreach (var parent in linkedItem.AsLoadoutItem().GetThisAndParents())
            {
                // First check if it's a LoadoutItemGroup, then if it's a CollectionGroup
                if (parent.TryGetAsLoadoutItemGroup(out var itemGroup) &&
                    itemGroup.TryGetAsCollectionGroup(out var collectionGroup))
                {
                    // Filter out read-only collections if requested
                    if (excludeReadOnlyCollections && collectionGroup.IsReadOnly)
                        break; // Skip this collection but continue looking up the parent chain

                    yield return (collectionGroup, linkedItem);
                    break; // Found the nearest collection, no need to go further up
                }
            }
        }
    }

    public IReadOnlyDictionary<CollectionGroup.ReadOnly, IReadOnlyList<(LibraryItem.ReadOnly libraryItem, LibraryLinkedLoadoutItem.ReadOnly linkedItem)>> CollectionsWithLibraryItems(IEnumerable<LibraryItem.ReadOnly> libraryItems, bool excludeReadOnlyCollections = false)
    {
        var dbToUse = _connection.Db;
        var result = new Dictionary<CollectionGroup.ReadOnly, List<(LibraryItem.ReadOnly, LibraryLinkedLoadoutItem.ReadOnly)>>();

        foreach (var libraryItem in libraryItems)
        {
            var linkedItems = LibraryLinkedLoadoutItem
                .FindByLibraryItem(dbToUse, libraryItem)
                .ToArray();

            foreach (var linkedItem in linkedItems)
            {
                // Walk up the parent chain to find the nearest collection group
                foreach (var parent in linkedItem.AsLoadoutItem().GetThisAndParents())
                {
                    // First check if it's a LoadoutItemGroup, then if it's a CollectionGroup
                    if (parent.TryGetAsLoadoutItemGroup(out var itemGroup) &&
                        itemGroup.TryGetAsCollectionGroup(out var collectionGroup))
                    {
                        // Filter out read-only collections if requested
                        if (excludeReadOnlyCollections && collectionGroup.IsReadOnly)
                            break; // Skip this collection but continue looking up the parent chain

                        if (!result.TryGetValue(collectionGroup, out var list))
                        {
                            list = new List<(LibraryItem.ReadOnly, LibraryLinkedLoadoutItem.ReadOnly)>();
                            result[collectionGroup] = list;
                        }
                        list.Add((libraryItem, linkedItem));
                        break; // Found the nearest collection, no need to go further up
                    }
                }
            }
        }

        return result.ToDictionary(
            kvp => kvp.Key,
            kvp => (IReadOnlyList<(LibraryItem.ReadOnly libraryItem, LibraryLinkedLoadoutItem.ReadOnly linkedItem)>)kvp.Value.AsReadOnly()
        );
    }

    public async Task<LibraryFile.New> AddLibraryFile(ITransaction transaction, AbsolutePath source)
    {
        return await AddLibraryFileJob.Create(_serviceProvider, transaction, filePath: source);
    }

    public async Task RemoveLibraryItems(IEnumerable<LibraryItem.ReadOnly> libraryItems, GarbageCollectorRunMode gcRunMode = GarbageCollectorRunMode.RunAsynchronously)
    {
        var ids = libraryItems.Select(item => item.LibraryItemId).Distinct().ToArray();
        if (ids.Length == 0) return;

        var basis = _connection.Db;
        using var tx = _connection.BeginTransaction();
        var groups = new HashSet<LoadoutItemGroupId>();
        foreach (var id in ids)
        {
            tx.ProtectAvailableArchive(basis, id);
            var linked = RemovableLinks(basis, id);
            tx.Add(new RequireUnchangedLinks(id, linked));
            groups.UnionWith(linked);
        }

        if (groups.Count > 0)
        {
            if (_loadoutManager is not IStagedRemoval removal)
                throw new InvalidOperationException("Unable to remove linked groups in this transaction.");
            removal.StageRemoval(tx, basis, groups.ToArray());
        }

        foreach (var id in ids) tx.Delete(id.Value, recursive: true);
        await tx.Commit();
        await _gcRunner.RunWithMode(gcRunMode);
    }

    private static HashSet<LoadoutItemGroupId> RemovableLinks(IDb db, LibraryItemId id)
    {
        var groups = new HashSet<LoadoutItemGroupId>();
        foreach (var link in LibraryLinkedLoadoutItem.FindByLibraryItem(db, id))
        {
            var item = db.RequireWritableItem(link.Id);
            if (item.Loadout.LoadoutKind == LoadoutKind.Checkpoint)
                throw new InvalidOperationException("A saved profile still requires this archive");
            var group = link.AsLoadoutItemGroup();
            if (!group.IsValid()) throw new InvalidOperationException("Invalid archive link.");
            groups.Add(group.LoadoutItemGroupId);
        }
        return groups;
    }

    private sealed class RequireUnchangedLinks(LibraryItemId id, HashSet<LoadoutItemGroupId> expected) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            if (!expected.SetEquals(RemovableLinks(basis, id)))
                throw new InvalidOperationException("Archive links changed during removal.");
        }
    }

    public ValueTask<LibraryItemReplacementResult> ReplaceLinkedItemsInAllLoadouts(
        LibraryItem.ReadOnly oldItem, LibraryItem.ReadOnly newItem, ReplaceLibraryItemOptions options) =>
        ReplaceLinkedBatch([(oldItem, newItem)], options);

    public ValueTask<LibraryItemReplacementResult> ReplaceLinkedItemsInAllLoadouts(
        IEnumerable<(LibraryItem.ReadOnly oldItem, LibraryItem.ReadOnly newItem)> replacements,
        ReplaceLibraryItemsOptions options) => ReplaceLinkedBatch(replacements, options.ToReplaceLibraryItemOptions());

    private async ValueTask<LibraryItemReplacementResult> ReplaceLinkedBatch(
        IEnumerable<(LibraryItem.ReadOnly oldItem, LibraryItem.ReadOnly newItem)> replacements, ReplaceLibraryItemOptions options)
    {
        try
        {
            var db = _connection.Db;
            var changes = new List<LoadoutReplacement>();
            foreach (var (oldItem, newItem) in replacements)
            {
                foreach (var (loadout, link) in LoadoutsWithLibraryItem(LibraryItem.Load(db, oldItem.Id)))
                {
                    if (loadout.LoadoutKind != LoadoutKind.Default ||
                        (options.TargetProfile.HasValue && loadout.LoadoutId != options.TargetProfile.Value)) continue;
                    var item = link.AsLoadoutItem();
                    if (options.IgnoreReadOnlyCollections && (!item.HasParent() ||
                        !item.Parent.TryGetAsCollectionGroup(out var owner) || owner.IsReadOnly)) continue;
                    changes.Add(new LoadoutReplacement(loadout.LoadoutId, link.AsLoadoutItemGroup().LoadoutItemGroupId,
                        oldItem.LibraryItemId, newItem.LibraryItemId));
                }
            }
            await _loadoutManager.ReplaceBatch(changes, confirmedDb: db);
            return LibraryItemReplacementResult.Success;
        }
        catch
        {
            return LibraryItemReplacementResult.FailedUnknownReason;
        }
    }
}
