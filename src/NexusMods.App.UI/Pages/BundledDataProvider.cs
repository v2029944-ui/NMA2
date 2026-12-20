using System.Reactive.Linq;
using DynamicData;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Collections.Json;
using NexusMods.Abstractions.Loadouts;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.DatomIterators;
using NexusMods.MnemonicDB.Abstractions.Query;
using NexusMods.Networking.NexusWebApi;
using UIObservableExtensions = NexusMods.App.UI.Extensions.ObservableExtensions;

namespace NexusMods.App.UI.Pages;

[UsedImplicitly]
public class BundledDataProvider : ILoadoutDataProvider
{
    private readonly IConnection _connection;
    private readonly NexusModsLibrary _library;

    public BundledDataProvider(IServiceProvider serviceProvider)
    {
        _connection = serviceProvider.GetRequiredService<IConnection>();
        _library = serviceProvider.GetRequiredService<NexusModsLibrary>();
    }

    private IObservable<IChangeSet<Datom, EntityId>> FilterLoadoutItems(LoadoutFilter loadoutFilter)
    {
        return _connection.ObserveDatoms(NexusCollectionBundledLoadoutGroup.PrimaryAttribute)
            .TrackSnapshot(loadoutFilter.Snapshot)
            .AsEntityIds()
            .FilterInStaticLoadout(_connection, loadoutFilter);
    }

    public IObservable<IChangeSet<CompositeItemModel<EntityId>, EntityId>> ObserveLoadoutItems(LoadoutFilter loadoutFilter)
    {
        ArgumentNullException.ThrowIfNull(loadoutFilter);
        var items = FilterLoadoutItems(loadoutFilter);
        return Observable.Defer(() =>
        {
            // The singleton provider must not retain an archive or a DB snapshot after the list closes.
            var manifests = new Dictionary<EntityId, IObservable<CollectionRoot>>();
            return items
                .TransformImmutable(datom => NexusCollectionBundledLoadoutGroup.Load(_connection.Db, datom.E))
                .Transform(item =>
                {
                    var file = item.CollectionLibraryFile;
                    if (!manifests.TryGetValue(file.Id, out var manifest))
                    {
                        manifest = CollectionManifest.Observe(token => _library.ParseCollectionJsonFile(file, token));
                        manifests.Add(file.Id, manifest);
                    }
                    return ToLoadoutItemModel(item, manifest);
                });
        });
    }

    public IObservable<int> CountLoadoutItems(LoadoutFilter loadoutFilter)
    {
        return FilterLoadoutItems(loadoutFilter).QueryWhenChanged(static query => query.Count).Prepend(0);
    }

    private CompositeItemModel<EntityId> ToLoadoutItemModel(NexusCollectionBundledLoadoutGroup.ReadOnly item, IObservable<CollectionRoot> manifest)
    {
        var loadoutItem = item.AsNexusCollectionItemLoadoutGroup().AsLoadoutItemGroup().AsLoadoutItem();

        var childrenObservable = UIObservableExtensions.ReturnFactory(() =>
            new ChangeSet<CompositeItemModel<EntityId>, EntityId>(
                [
                    new Change<CompositeItemModel<EntityId>, EntityId>(ChangeReason.Add, item.Id, ToBundledChildLoadoutItemModel(_connection, loadoutItem)),
                ]
            )
        );
        var parentItemModel = new CompositeItemModel<EntityId>(item.Id)
        {
            // This factory always returns one child. Only create its subscriptions on expansion.
            HasChildrenObservable = Observable.Return(true),
            ChildrenObservable = childrenObservable,
        };

        CollectionManifest.AddDetails(parentItemModel, loadoutItem.Name, manifest, item.BundleDownload.AsCollectionDownload());
        parentItemModel.Add(SharedColumns.InstalledDate.ComponentKey, new DateComponent(value: item.GetCreatedAt()));
        parentItemModel.Add(LoadoutColumns.EnabledState.LoadoutItemIdsComponentKey, new LoadoutComponents.LoadoutItemIds(loadoutItem));
        parentItemModel.Add(LoadoutColumns.EnabledState.ViewModFilesComponentKey, new SharedComponents.ViewModFilesAction(isEnabled: true));


        LoadoutDataProviderHelper.AddCollection(_connection, parentItemModel, loadoutItem);
        LoadoutDataProviderHelper.AddParentCollectionDisabled(_connection, parentItemModel, loadoutItem);
        LoadoutDataProviderHelper.AddLockedEnabledState(parentItemModel, loadoutItem);
        LoadoutDataProviderHelper.AddEnabledStateToggle(_connection, parentItemModel, loadoutItem);
        LoadoutDataProviderHelper.AddViewModPageActionComponent(parentItemModel, isEnabled: false);
        LoadoutDataProviderHelper.AddUninstallItemComponent(parentItemModel, loadoutItem);

        return parentItemModel;
    }

    private static CompositeItemModel<EntityId> ToBundledChildLoadoutItemModel(IConnection connection, LoadoutItem.ReadOnly loadoutItem)
    {
        var childModel = LoadoutDataProviderHelper.ToChildItemModel(connection, loadoutItem);
        LoadoutDataProviderHelper.AddViewModPageActionComponent(childModel, isEnabled: false);
        return childModel;
    }
}
