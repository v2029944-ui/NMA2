using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.App.UI.Controls.Navigation;
using NexusMods.MnemonicDB.Abstractions;
using OneOf;
using R3;

namespace NexusMods.App.UI.Pages.LoadoutPage;

public readonly record struct ToggleEnableStateMessage(LoadoutItemId[] Ids);
public readonly record struct OpenCollectionMessage(LoadoutItemId[] Ids, NavigationInformation NavigationInformation);
public readonly record struct ViewModPageMessage(LoadoutItemId[] Ids);
public readonly record struct ViewModFilesMessage(LoadoutItemId[] Ids, NavigationInformation NavigationInformation);
public readonly record struct UninstallItemMessage(LoadoutItemId[] Ids);

public class LoadoutTreeDataGridAdapter :
    TreeDataGridAdapter<CompositeItemModel<EntityId>, EntityId>,
    ITreeDataGirdMessageAdapter<OneOf<ToggleEnableStateMessage, OpenCollectionMessage, ViewModPageMessage, ViewModFilesMessage, UninstallItemMessage>>
{
    public Subject<OneOf<ToggleEnableStateMessage, OpenCollectionMessage, ViewModPageMessage, ViewModFilesMessage, UninstallItemMessage>> MessageSubject { get; } = new();

    private readonly ILoadoutDataProvider[] _loadoutDataProviders;
    private readonly LoadoutFilter _loadoutFilter;
    private readonly IConnection _connection;

    public LoadoutTreeDataGridAdapter(IServiceProvider serviceProvider, LoadoutFilter loadoutFilter) : base(serviceProvider, yieldToInput: true)
    {
        _loadoutDataProviders = serviceProvider.GetServices<ILoadoutDataProvider>().ToArray();
        _loadoutFilter = loadoutFilter;
        _connection = serviceProvider.GetRequiredService<IConnection>();
    }

    protected override IObservable<IChangeSet<CompositeItemModel<EntityId>, EntityId>> GetRootsObservable(bool viewHierarchical)
    {
        return ReadSnapshot(snapshot =>
            {
                var filter = new LoadoutFilter
                {
                    LoadoutId = _loadoutFilter.LoadoutId,
                    CollectionGroupId = _loadoutFilter.CollectionGroupId,
                    Snapshot = snapshot,
                };
                return _loadoutDataProviders.Select(provider => provider.ObserveLoadoutItems(filter)).ToArray().MergeChangeSets();
            });
    }

    protected override void BindRowCommands(CompositeItemModel<EntityId> model)
    {
        ArgumentNullException.ThrowIfNull(model);
        BindToggleCommands(model);
        BindCollectionCommands(model);
        BindPageCommands(model);
    }

    private void BindToggleCommands(CompositeItemModel<EntityId> model)
    {
        model.SubscribeToComponentAndTrack<LoadoutComponents.EnabledStateToggle, LoadoutTreeDataGridAdapter>(
            key: LoadoutColumns.EnabledState.EnabledStateToggleComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.CommandToggle.Subscribe((self, itemModel, component), static (_, tuple) =>
                {
                    var (self, itemModel, _) = tuple;
                    var ids = GetLoadoutItemIds(itemModel).ToArray();

                    self.MessageSubject.OnNext(new ToggleEnableStateMessage(ids));
                }
            )
        );

        model.SubscribeToComponentAndTrack<LoadoutComponents.ParentCollectionDisabled, LoadoutTreeDataGridAdapter>(
            key: LoadoutColumns.EnabledState.ParentCollectionDisabledComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.ButtonCommand.Subscribe((self, itemModel, component), static (navInfo, tuple) =>
                {
                    var (self, itemModel, _) = tuple;
                    var ids = GetLoadoutItemIds(itemModel).ToArray();

                    self.MessageSubject.OnNext(new OpenCollectionMessage(ids, navInfo));
                }
            )
        );

    }

    private void BindCollectionCommands(CompositeItemModel<EntityId> model)
    {
        model.SubscribeToComponentAndTrack<LoadoutComponents.LockedEnabledState, LoadoutTreeDataGridAdapter>(
            key: LoadoutColumns.EnabledState.LockedEnabledStateComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.ButtonCommand.Subscribe((self, itemModel, component), static (navInfo, tuple) =>
                {
                    var (self, itemModel, _) = tuple;
                    var ids = GetLoadoutItemIds(itemModel).ToArray();

                    self.MessageSubject.OnNext(new OpenCollectionMessage(ids, navInfo));
                }
            )
        );

        model.SubscribeToComponentAndTrack<LoadoutComponents.MixLockedAndParentDisabled, LoadoutTreeDataGridAdapter>(
            key: LoadoutColumns.EnabledState.MixLockedAndParentDisabledComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.ButtonCommand.Subscribe((self, itemModel, component), static (navInfo, tuple) =>
                {
                    var (self, itemModel, _) = tuple;
                    var ids = GetLoadoutItemIds(itemModel).ToArray();

                    self.MessageSubject.OnNext(new OpenCollectionMessage(ids, navInfo));
                }
            )
        );

    }

    private void BindPageCommands(CompositeItemModel<EntityId> model)
    {
        model.SubscribeToComponentAndTrack<SharedComponents.ViewModPageAction, LoadoutTreeDataGridAdapter>(
            key: LoadoutColumns.EnabledState.ViewModPageComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.CommandViewModPage.Subscribe((self, itemModel, component), static (_, state) =>
            {
                var (self, model, _) = state;
                var ids = GetLoadoutItemIds(model).ToArray();

                self.MessageSubject.OnNext(new ViewModPageMessage(ids));
            })
        );

        model.SubscribeToComponentAndTrack<SharedComponents.ViewModFilesAction, LoadoutTreeDataGridAdapter>(
            key: LoadoutColumns.EnabledState.ViewModFilesComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.Command.Subscribe((self, itemModel, component), static (navInfo, tuple) =>
            {
                var (self, model, _) = tuple;
                var ids = GetLoadoutItemIds(model).ToArray();

                self.MessageSubject.OnNext(new ViewModFilesMessage(ids, navInfo));
            })
        );

        model.SubscribeToComponentAndTrack<SharedComponents.UninstallItemAction, LoadoutTreeDataGridAdapter>(
            key: LoadoutColumns.EnabledState.UninstallItemComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.CommandUninstallItem.Subscribe((self, itemModel, component), static (_, state) =>
            {
                var (self, model, _) = state;
                var ids = GetLoadoutItemIds(model).ToArray();

                self.MessageSubject.OnNext(new UninstallItemMessage(ids));
            })
        );
    }

    private static IEnumerable<LoadoutItemId> GetLoadoutItemIds(CompositeItemModel<EntityId> itemModel)
    {
        return itemModel.Get<LoadoutComponents.LoadoutItemIds>(LoadoutColumns.EnabledState.LoadoutItemIdsComponentKey).ItemIds;
    }

    protected override IColumn<CompositeItemModel<EntityId>>[] CreateColumns(bool viewHierarchical)
    {
        var nameColumn = ColumnCreator.Create<EntityId, SharedColumns.Name>(
            width: new GridLength(1, GridUnitType.Star), minWidth: new GridLength(184));

        return
        [
            viewHierarchical ? ITreeDataGridItemModel<CompositeItemModel<EntityId>, EntityId>.CreateExpanderColumn(nameColumn) : nameColumn,
            ColumnCreator.Create<EntityId, LibraryColumns.ItemVersion>(),
            ColumnCreator.Create<EntityId, SharedColumns.InstalledDate>(sortDirection: ListSortDirection.Descending),
            ColumnCreator.Create<EntityId, LoadoutColumns.Collections>(),
            ColumnCreator.Create<EntityId, LoadoutColumns.EnabledState>(),
        ];
    }

    private bool _isDisposed;

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isDisposed)
        {
            MessageSubject.Dispose();
            _isDisposed = true;
        }

        base.Dispose(disposing);
    }
}
