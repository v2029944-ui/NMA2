using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using DynamicData;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Extensions;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using UIObservableExtensions = NexusMods.App.UI.Extensions.ObservableExtensions;

namespace NexusMods.App.UI.Pages;

[UsedImplicitly]
internal class LocalFileDataProvider : ILibraryDataProvider, ILoadoutDataProvider
{
    private readonly IConnection _connection;
    private readonly IServiceProvider _services;
    private readonly ProfileFeed<IChangeSet<Row, EntityId>?> _profiles = new();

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
        return LibraryFiles(libraryFilter)
            .SelectMany(InitialBatches)
            .Transform(row => ToLibraryItemModel(row, hints));
    }

    // The left-menu counts, library and loadout share data, never the disposable UI rows.
    private IObservable<IChangeSet<Row, EntityId>> Rows(LoadoutId profile, Action? loaded) =>
        _profiles.Observe(profile, () => ShareRows(profile)).OffUi()
            .Do(batch => { if (batch is null) loaded?.Invoke(); })
            .Where(batch => batch is not null)
            .Select(batch => batch!);

    private IObservable<IChangeSet<Row, EntityId>?> ShareRows(LoadoutId profile)
    {
        // Joins and RefCount suppress empty batches. Replay a boundary after the first
        // file snapshot, behind the cached rows, including for late subscribers.
        var boundary = new TaskCompletionSource<IChangeSet<Row, EntityId>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rows = BuildRows(profile, () => boundary.TrySetResult(null)).RefCount();
        return rows.Merge(boundary.Task.ToObservable());
    }

    private IObservable<IChangeSet<Row, EntityId>> BuildRows(LoadoutId profile, Action loaded)
    {
        // MnemonicDB sends an initial snapshot even for an empty database. Wait for it
        // before publishing files, otherwise a racing file can briefly look uninstalled
        // and be replaced before the first version hint arrives. Wait before filtering
        // because a profile with no links must also show the whole library.
        var files = LibraryLinkedLoadoutItem.ObserveAll(_connection).OffUi().Publish(changes =>
        {
            var links = changes.Filter(link => link.AsLoadoutItem().LoadoutId == profile);
            return changes.Take(1)
                .SelectMany(_ => LocalFile.ObserveAll(_connection).OffUi().AfterFirstSnapshot(loaded))
                .LeftJoinMany(links, static link => link.LibraryItemId.Value, Join);
        });

        // A download may belong to multiple collections, and multiple archives may share its hash.
        // Group once per list instead of observing every collection separately for every archive.
        return CollectionDownloadExternal.ObserveAll(_connection)
            .GroupWithImmutableState(static download => (true, download.Md5))
            .RightJoin(files, static row => row.File.AsLibraryFile().Md5 is { HasValue: true } hash ? (true, hash.Value) : default,
                static (group, row) => group.HasValue
                    ? row with
                    {
                        Downloads = group.Value.Items.Select(d => d.AsCollectionDownload().CollectionRevision.Collection)
                        .DistinctBy(collection => collection.Id).Select(collection => collection.Name).ToArray()
                    }
                    : row);
    }

    public IObservable<int> CountLibraryItems(LibraryFilter libraryFilter)
    {
        return LibraryFiles(libraryFilter)
            .QueryWhenChanged(query => query.Count)
            .Prepend(0);
    }

    private IObservable<IChangeSet<Row, EntityId>> LibraryFiles(LibraryFilter filter) =>
        Rows(filter.LoadoutId, filter.Snapshot?.BeginRead()).Filter(row => !row.File.TargetGame.HasValue || row.File.TargetGame.Value == filter.Game.GameId);

    // Only the initial snapshot can be rendered incrementally. Preserve each subsequent
    // transaction (especially remove + add on update) as one change set in source order.
    private static IEnumerable<IChangeSet<Row, EntityId>> InitialBatches(IChangeSet<Row, EntityId> changes, int index)
    {
        const int batchSize = 256;
        if (index != 0 || changes.Count <= batchSize || changes.Adds != changes.Count)
        {
            yield return changes;
            yield break;
        }

        var rows = new ChangeSet<Row, EntityId>(batchSize);
        foreach (var change in changes)
        {
            rows.Add(change);
            if (rows.Count < batchSize) continue;
            yield return rows;
            rows = new ChangeSet<Row, EntityId>(batchSize);
        }
        if (rows.Count != 0) yield return rows;
    }

    private sealed record Row(LocalFile.ReadOnly File, LoadoutItem.ReadOnly[] Uses)
    {
        public string[] Downloads { get; init; } = [];

        public IObservable<IChangeSet<LoadoutItem.ReadOnly, EntityId>> ObserveUses() =>
            UIObservableExtensions.ReturnFactory<IChangeSet<LoadoutItem.ReadOnly, EntityId>>(() =>
                new ChangeSet<LoadoutItem.ReadOnly, EntityId>(Uses.Select(item =>
                    new Change<LoadoutItem.ReadOnly, EntityId>(ChangeReason.Add, item.Id, item))));
    }

    private static Row Join(LocalFile.ReadOnly file,
        DynamicData.IGrouping<LibraryLinkedLoadoutItem.ReadOnly, EntityId, EntityId> links) =>
        new(file, links.Items.Select(link => link.AsLoadoutItem()).ToArray());

    private CompositeItemModel<EntityId> ToLibraryItemModel(Row row, VersionHints hints)
    {
        var localFile = row.File;
        var childrenObservable = UIObservableExtensions.ReturnFactory(() =>
        {
            var itemModel = new CompositeItemModel<EntityId>(localFile.Id);
            SetupLibraryItemModel(itemModel, row, hints);

            return new ChangeSet<CompositeItemModel<EntityId>, EntityId>([
                new Change<CompositeItemModel<EntityId>, EntityId>(
                    reason: ChangeReason.Add,
                    key: localFile.Id,
                    current: itemModel
                )]
            );
        });

        var parentItemModel = new CompositeItemModel<EntityId>(localFile.Id)
        {
            // This factory always returns one child. Only create its subscriptions on expansion.
            HasChildrenObservable = TreeDataGridItemModel.AlwaysHasChildren,
            ChildrenObservable = childrenObservable,
        };

        SetupLibraryItemModel(parentItemModel, row, hints);

        return parentItemModel;
    }

    private void SetupLibraryItemModel(CompositeItemModel<EntityId> itemModel, Row row, VersionHints hints)
    {
        var localFile = row.File;
        AddDetails(itemModel, localFile, hints, displayName: true);
        itemModel.AddOwned(LibraryColumns.DownloadedDate.ComponentKey, localFile.RowCreatedAt(), static date => new DateComponent(date));
        itemModel.Add(SharedColumns.ItemSize.ComponentKey, new SizeComponent(value: localFile.AsLibraryFile().Size));
        itemModel.Add(LibraryColumns.Actions.LibraryItemIdsComponentKey, new LibraryComponents.LibraryItemIds(localFile.AsLibraryFile().AsLibraryItem()));

        var installed = row.Uses.Length > 0;
        if (installed)
            itemModel.AddOwned(SharedColumns.InstalledDate.ComponentKey, row.Uses.Min(item => item.RowCreatedAt()), static date => new DateComponent(date));
        itemModel.AddOwned(LibraryColumns.Actions.InstallComponentKey, installed,
            static value => new LibraryComponents.InstallAction(new ValueComponent<bool>(value)));
        LibraryDataProviderHelper.AddViewChangelogActionComponent(itemModel, isEnabled: false);
        LibraryDataProviderHelper.AddViewModPageActionComponent(itemModel, isEnabled: false);

        var names = row.Uses.Where(item => item.HasParent()).DistinctBy(item => item.ParentId)
            .Select(item => item.Parent.AsLoadoutItem().Name).Order(StringComparer.CurrentCulture).ToArray();
        var downloads = row.Downloads.Except(names, StringComparer.Ordinal).Order(StringComparer.CurrentCulture).ToArray();
        if (names.Length + downloads.Length > 0)
            itemModel.AddOwned(LibraryColumns.Collections.RelatedCollectionsComponentKey, (names, downloads),
                static pair => new LibraryComponents.RelatedCollectionsComponent(string.Join(", ", pair.names), string.Join(", ", pair.downloads)));
    }

    private IObservable<IChangeSet<Row, EntityId>> FilterLoadoutItems(LoadoutFilter filter)
    {
        var rows = Rows(filter.LoadoutId, filter.Snapshot?.BeginRead());
        if (filter.CollectionGroupId.HasValue)
        {
            var group = filter.CollectionGroupId.Value;
            rows = rows.Transform(row => row with { Uses = row.Uses.Where(item => item.IsChildOf(group)).ToArray() });
        }
        return rows.Filter(static row => row.Uses.Length != 0);
    }

    public IObservable<IChangeSet<CompositeItemModel<EntityId>, EntityId>> ObserveLoadoutItems(LoadoutFilter loadoutFilter)
    {
        var hints = new VersionHints(_services, loadoutFilter.LoadoutId);
        var toggles = new LoadoutToggleIndex(_connection);
        return FilterLoadoutItems(loadoutFilter)
            .SelectMany(InitialBatches)
            .Transform(row => ToLoadoutItemModel(row, hints, toggles));
    }

    public IObservable<int> CountLoadoutItems(LoadoutFilter loadoutFilter)
    {
        return FilterLoadoutItems(loadoutFilter).QueryWhenChanged(static query => query.Count).Prepend(0);
    }

    private CompositeItemModel<EntityId> ToLoadoutItemModel(Row row, VersionHints hints, LoadoutToggleIndex toggles)
    {
        var localFile = row.File;
        var linkedItemsObservable = row.ObserveUses();
        var childrenObservable = linkedItemsObservable.Transform(loadoutItem => ToLocalChildLoadoutItemModel(_connection, loadoutItem, hints));

        var parentItemModel = new CompositeItemModel<EntityId>(localFile.Id)
        {
            HasChildrenObservable = row.Uses.Length == 0 ? TreeDataGridItemModel.NeverHasChildren : TreeDataGridItemModel.AlwaysHasChildren,
            ChildrenObservable = childrenObservable,
        };

        AddDetails(parentItemModel, localFile, hints, displayName: true);

        LoadoutDataProviderHelper.AddViewModPageActionComponent(parentItemModel, isEnabled: false);
        LoadoutDataProviderHelper.AddViewModFilesActionComponent(parentItemModel, linkedItemsObservable);
        if (row.Uses is [var only])
        {
            // For one installation the aggregate values are the item's values. Still observe
            // the entire parent chain so toggling a collection immediately affects its mods.
            parentItemModel.AddOwned(SharedColumns.InstalledDate.ComponentKey, only.RowCreatedAt(), static date => new DateComponent(date));
            parentItemModel.AddOwned(LoadoutColumns.EnabledState.LoadoutItemIdsComponentKey, only, static item => new LoadoutComponents.LoadoutItemIds(item));
            parentItemModel.AddOwned(LoadoutColumns.EnabledState.EnabledStateToggleComponentKey, (only, toggles),
                static row => new LoadoutComponents.EnabledStateToggle(new ValueComponent<bool?>(row.only.IsEnabled(), row.toggles.Enabled(row.only))));
            LoadoutDataProviderHelper.AddCollection(_connection, parentItemModel, only);
            if (only.Parent.TryGetAsCollectionGroup(out var collection))
                parentItemModel.AddObservable(LoadoutColumns.EnabledState.ParentCollectionDisabledComponentKey,
                    toggles.Disabled(collection.Id), static () => new LoadoutComponents.ParentCollectionDisabled());
            LoadoutDataProviderHelper.AddLockedEnabledState(parentItemModel, only);
            LoadoutDataProviderHelper.AddUninstallItemComponent(parentItemModel, only);
            return parentItemModel;
        }

        LoadoutDataProviderHelper.AddDateComponent(parentItemModel, localFile.RowCreatedAt(), linkedItemsObservable);
        LoadoutDataProviderHelper.AddCollections(parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddParentCollectionsDisabled(_connection, parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddMixLockedAndParentDisabled(_connection, parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddLockedEnabledStates(parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddEnabledStateToggle(_connection, parentItemModel, linkedItemsObservable);
        LoadoutDataProviderHelper.AddLoadoutItemIds(parentItemModel, linkedItemsObservable);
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
        var catalog = _services.GetRequiredService<IUpdateCatalog>();
        var fallback = catalog.DisplayDetails(file, out _);
        NameComponent? derivedName = null;
        if (displayName)
        {
            var userName = file.AsLibraryItem().Name;
            var fromFile = string.Equals(userName, file.FileName.ToString(), StringComparison.OrdinalIgnoreCase);
            model.AddOwned(SharedColumns.Name.NameComponentKey, fromFile ? fallback.Name : userName,
                static value => new NameComponent(value));
            if (fromFile) derivedName = model.Get<NameComponent>(SharedColumns.Name.NameComponentKey);
        }

        model.AddOwned(LibraryColumns.ItemVersion.CurrentVersionComponentKey,
            string.IsNullOrWhiteSpace(fallback.Version) ? "—" : fallback.Version, static value => new VersionComponent(value));
        var version = model.Get<VersionComponent>(LibraryColumns.ItemVersion.CurrentVersionComponentKey);
        hints.Bind(model, local.Id, version, derivedName, showActions: displayName);
        var changes = hints.ObserveArtwork(local.Id);
        var artwork = ModArtwork.For(_services);
        var images = changes.Select(hint => (Info: hint?.Info ?? fallback, hint?.Page)).DistinctUntilChanged()
            .Select(value => artwork.Observe(value.Info, value.Page)).Switch();
        model.AddOwned(SharedColumns.Name.ImageComponentKey, images,
            static source => ImageComponent.WhenVisible(ImagePipelines.ModPageThumbnailFallback, source));
    }
}
