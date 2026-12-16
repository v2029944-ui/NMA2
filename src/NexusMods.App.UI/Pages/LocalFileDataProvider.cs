using System.Reactive.Linq;
using DynamicData;
using DynamicData.Aggregation;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Workbench;
using NexusMods.Sdk.FileStore;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.Query;
using NexusMods.MnemonicDB.Abstractions.ValueSerializers;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Library;
using UIObservableExtensions = NexusMods.App.UI.Extensions.ObservableExtensions;

namespace NexusMods.App.UI.Pages;

[UsedImplicitly]
internal class LocalFileDataProvider : ILibraryDataProvider, ILoadoutDataProvider
{
    private readonly IConnection _connection;
    private readonly IServiceProvider _services;

    public LocalFileDataProvider(IServiceProvider serviceProvider)
    {
        _services = serviceProvider;
        _connection = serviceProvider.GetRequiredService<IConnection>();
    }

    // Removing a game must not discard local archives from the library.
    public LibraryFile.ReadOnly[] GetAllFiles(GameId gameId, IDb? db = null) => [];

    public IObservable<IChangeSet<CompositeItemModel<EntityId>, EntityId>> ObserveLibraryItems(LibraryFilter libraryFilter)
    {
        var hints = new VersionHints(_services, libraryFilter.LoadoutId);
        return LibraryFiles(libraryFilter.Game.GameId)
            .Transform(localFile => ToLibraryItemModel(libraryFilter, localFile, hints));
    }

    public IObservable<int> CountLibraryItems(LibraryFilter libraryFilter)
    {
        return LibraryFiles(libraryFilter.Game.GameId)
            .QueryWhenChanged(query => query.Count)
            .Prepend(0);
    }

    private IObservable<IChangeSet<LocalFile.ReadOnly, EntityId>> LibraryFiles(GameId game) =>
        LocalFile.ObserveAll(_connection)
            .FilterImmutable(file => !file.TargetGame.HasValue || file.TargetGame.Value == game);

    private CompositeItemModel<EntityId> ToLibraryItemModel(LibraryFilter libraryFilter, LocalFile.ReadOnly localFile, VersionHints hints)
    {
        var linkedLoadoutItemsObservable = LibraryDataProviderHelper
            .GetLinkedLoadoutItems(_connection, libraryFilter, localFile.Id)
            .RefCount();

        var childrenObservable = UIObservableExtensions.ReturnFactory(() =>
        {
            var itemModel = new CompositeItemModel<EntityId>(localFile.Id);
            SetupLibraryItemModel(itemModel, localFile, linkedLoadoutItemsObservable, hints);
            hints.Add(itemModel);

            return new ChangeSet<CompositeItemModel<EntityId>, EntityId>([
                new Change<CompositeItemModel<EntityId>, EntityId>(
                    reason: ChangeReason.Add,
                    key: localFile.Id,
                    current: itemModel
                )]
            );
        });
        
        var hasChildrenObservable = childrenObservable.IsNotEmpty();

        var parentItemModel = new CompositeItemModel<EntityId>(localFile.Id)
        {
            HasChildrenObservable = hasChildrenObservable,
            ChildrenObservable = childrenObservable,
        };

        SetupLibraryItemModel(parentItemModel, localFile, linkedLoadoutItemsObservable, hints);
        hints.Add(parentItemModel);

        return parentItemModel;
    }

    private void SetupLibraryItemModel(
        CompositeItemModel<EntityId> itemModel,
        LocalFile.ReadOnly localFile,
        IObservable<IChangeSet<LoadoutItem.ReadOnly, EntityId>> linkedLoadoutItemsObservable,
        VersionHints hints)
    {
        AddDetails(itemModel, localFile, hints, displayName: true);
        itemModel.Add(LibraryColumns.DownloadedDate.ComponentKey, new DateComponent(value: localFile.GetCreatedAt()));
        itemModel.Add(SharedColumns.ItemSize.ComponentKey, new SizeComponent(value: localFile.AsLibraryFile().Size));
        itemModel.Add(LibraryColumns.Actions.LibraryItemIdsComponentKey, new LibraryComponents.LibraryItemIds(localFile.AsLibraryFile().AsLibraryItem()));

        LibraryDataProviderHelper.AddInstalledDateComponent(itemModel, linkedLoadoutItemsObservable);
        LibraryDataProviderHelper.AddInstallActionComponent(itemModel, linkedLoadoutItemsObservable);
        LibraryDataProviderHelper.AddViewChangelogActionComponent(itemModel, isEnabled: false);
        LibraryDataProviderHelper.AddViewModPageActionComponent(itemModel, isEnabled: false);
        LibraryDataProviderHelper.AddHideUpdatesActionComponent(itemModel, isEnabled: false, isVisible: false);
        
        // Get related collections
        var md5 = localFile.AsLibraryFile().Md5;
        if (!md5.HasValue)
        {
            LibraryDataProviderHelper.AddRelatedCollectionsComponent(itemModel, linkedLoadoutItemsObservable);
        }
        else
        {
            var conn = localFile.Db.Connection;

            var relatedDownloadedCollectionsObservable = conn
                .ObserveDatoms(CollectionDownloadExternal.Md5)
                .FilterImmutable(datom => Md5Value.From(UInt128Serializer.Read(datom.ValueSpan)) == md5.Value)
                .AsEntityIds()
                .Distinct()
                .Transform(datom => NexusMods.Abstractions.NexusModsLibrary.Models.CollectionDownload.Load(conn.Db, datom.E).CollectionRevision.Collection)
                .ChangeKey(collection => collection.Id);
            
            LibraryDataProviderHelper.AddRelatedCollectionsComponent(itemModel, linkedLoadoutItemsObservable, relatedDownloadedCollectionsObservable );
        }
        
    }

    private IObservable<IChangeSet<LocalFile.ReadOnly, EntityId>> FilterLoadoutItems(LoadoutFilter loadoutFilter)
    {
        return LocalFile
            .ObserveAll(_connection)
            .FilterOnObservable((_, entityId) => _connection
                .ObserveDatoms(LibraryLinkedLoadoutItem.LibraryItemId, entityId)
                .AsEntityIds()
                .FilterInStaticLoadout(_connection, loadoutFilter)
                .IsNotEmpty()
            );
    }

    public IObservable<IChangeSet<CompositeItemModel<EntityId>, EntityId>> ObserveLoadoutItems(LoadoutFilter loadoutFilter)
    {
        var hints = new VersionHints(_services, loadoutFilter.LoadoutId);
        return FilterLoadoutItems(loadoutFilter).Transform(localFile => ToLoadoutItemModel(loadoutFilter, localFile, hints));
    }

    public IObservable<int> CountLoadoutItems(LoadoutFilter loadoutFilter)
    {
        return FilterLoadoutItems(loadoutFilter).QueryWhenChanged(static query => query.Count).Prepend(0);
    }

    private CompositeItemModel<EntityId> ToLoadoutItemModel(LoadoutFilter loadoutFilter, LocalFile.ReadOnly localFile, VersionHints hints)
    {
        var linkedItemsObservable = _connection.ObserveDatoms(LibraryLinkedLoadoutItem.LibraryItem, localFile)
            .AsEntityIds()
            .FilterInStaticLoadout(_connection, loadoutFilter)
            .Transform(datom => LoadoutItem.Load(_connection.Db, datom.E))
            .RefCount();

        var hasChildrenObservable = linkedItemsObservable.IsNotEmpty();
        var childrenObservable = linkedItemsObservable.Transform(loadoutItem => ToLocalChildLoadoutItemModel(_connection, loadoutItem, hints));

        var parentItemModel = new CompositeItemModel<EntityId>(localFile.Id)
        {
            HasChildrenObservable = hasChildrenObservable,
            ChildrenObservable = childrenObservable,
        };

        AddDetails(parentItemModel, localFile, hints, displayName: true);
        hints.Add(parentItemModel);

        LoadoutDataProviderHelper.AddDateComponent(parentItemModel, localFile.GetCreatedAt(), linkedItemsObservable);
        LoadoutDataProviderHelper.AddCollections(parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddParentCollectionsDisabled(_connection, parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddMixLockedAndParentDisabled(_connection, parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddLockedEnabledStates(parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddEnabledStateToggle(_connection, parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddLoadoutItemIds(parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddViewModPageActionComponent(parentItemModel, isEnabled: false);
        LoadoutDataProviderHelper.AddViewModFilesActionComponent(parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddUninstallItemComponent(parentItemModel, linkedItemsObservable);

        return parentItemModel;
    }
    
    private CompositeItemModel<EntityId> ToLocalChildLoadoutItemModel(IConnection connection, LoadoutItem.ReadOnly loadoutItem, VersionHints hints)
    {
        var childModel = LoadoutDataProviderHelper.ToChildItemModel(connection, loadoutItem);
        if (LibraryLinkedLoadoutItem.LibraryItem.TryGetValue(loadoutItem, out var id))
            AddDetails(childModel, LocalFile.Load(connection.Db, id), hints);
        LoadoutDataProviderHelper.AddViewModPageActionComponent(childModel, isEnabled: false);
        return childModel;
    }

    private void AddDetails(CompositeItemModel<EntityId> model, LocalFile.ReadOnly local, VersionHints hints,
        bool displayName = false)
    {
        var file = local.AsLibraryFile();
        var fallback = ModDetails.FromName(file.FileName.ToString());
        // Read package metadata from the file store only when the row is being displayed.
        var details = Observable.FromAsync(token => Task.Run(async () =>
            await ModDetails.ReadAsync(file, _services.GetRequiredService<IFileStore>(), token), token))
            .Catch<ModDetails, Exception>(_ => Observable.Return(fallback))
            .Replay(1).RefCount();
        if (displayName)
        {
            var userName = file.AsLibraryItem().Name;
            var fromFile = string.Equals(userName, file.FileName.ToString(), StringComparison.OrdinalIgnoreCase);
            model.Add(SharedColumns.Name.NameComponentKey, fromFile ?
                new NameComponent(fallback.Name, details.Select(info => info.Name)) : new NameComponent(userName));
        }
        static string Label(ModDetails info) => string.IsNullOrWhiteSpace(info.Version) ? "—" : info.Version;
        model.Add(LibraryColumns.ItemVersion.CurrentVersionComponentKey,
            new VersionComponent(Label(fallback), details.Select(Label)));
        var artwork = ModArtwork.For(_services);
        model.Add(SharedColumns.Name.ImageComponentKey, new ImageComponent(ImagePipelines.ModPageThumbnailFallback,
            details.CombineLatest(hints.ObserveArtwork(local.Id),
                (info, hint) => artwork.Observe(hint?.Info ?? info, hint?.Page)).Switch()));
    }
}
