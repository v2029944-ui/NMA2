using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Media.Imaging;
using DynamicData;
using NexusMods.Sdk;
using DynamicData.Binding;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.HyperDuck;
using NexusMods.MnemonicDB.Abstractions;
using Humanizer;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Resources;
using NexusMods.UI.Sdk;
using R3;
using ReactiveUI;

namespace NexusMods.App.UI.Pages.Sorting;

using ConflictMessage = OneOf.OneOf<FileConflictsTreeDataGridAdapter.ViewConflictsMessage,
    FileConflictsTreeDataGridAdapter.MoveUpCommandPayload, FileConflictsTreeDataGridAdapter.MoveDownCommandPayload>;

public sealed class FileConflictsTreeDataGridAdapter : TreeDataGridAdapter<CompositeItemModel<EntityId>, EntityId>,
    ITreeDataGirdMessageAdapter<ConflictMessage>
{
    internal sealed record Conflict(FileConflictParticipant Winner, FileConflictParticipant Loser)
    {
        internal EntityId? WinnerPriorityId => Winner.PriorityId;
        internal EntityId? LoserPriorityId => Loser.PriorityId;
    }

    internal sealed record ViewConflictsMessage(LoadoutItemGroupPriorityId PriorityId, IReadOnlyList<Conflict> Conflicts);
    internal readonly record struct MoveUpCommandPayload(CompositeItemModel<EntityId> Item);
    internal readonly record struct MoveDownCommandPayload(CompositeItemModel<EntityId> Item);

    private readonly IConnection _connection;
    private readonly ILoadoutSynchronizer _synchronizer;
    private readonly IResourceLoader<EntityId, Bitmap> _modPageThumbnailPipeline;
    private readonly LoadoutId _loadoutId;
    private readonly IDisposable _activationDisposable;

    private readonly Observable<ListSortDirection> _sortDirectionObservable;
    internal Subject<ConflictMessage> MessageSubject { get; } = new();
    Subject<ConflictMessage> ITreeDataGirdMessageAdapter<ConflictMessage>.MessageSubject => MessageSubject;

    public FileConflictsTreeDataGridAdapter(
        IServiceProvider serviceProvider,
        IConnection connection,
        ILoadoutSynchronizer synchronizer,
        Observable<ListSortDirection> sortDirectionObservable,
        LoadoutId loadoutId) : base(serviceProvider)
    {
        _connection = connection;
        _synchronizer = synchronizer;
        _loadoutId = loadoutId;
        _modPageThumbnailPipeline = ImagePipelines.GetModPageThumbnailPipeline(serviceProvider);

        var ascendingComparer = SortExpressionComparer<CompositeItemModel<EntityId>>.Ascending(
            item => item.Get<SharedComponents.IndexComponent>(FileConflictsColumns.IndexColumn.IndexComponentKey).SortIndex.Value
        );

        var descendingComparer = SortExpressionComparer<CompositeItemModel<EntityId>>.Descending(
            item => item.Get<SharedComponents.IndexComponent>(FileConflictsColumns.IndexColumn.IndexComponentKey).SortIndex.Value
        );

        _sortDirectionObservable = sortDirectionObservable;
        var comparerObservable = sortDirectionObservable
            .Select(direction => direction == ListSortDirection.Ascending ? ascendingComparer : descendingComparer)
            .DistinctUntilChanged();

        _activationDisposable = this.WhenActivated((self, disposables) =>
        {
            comparerObservable
                .Subscribe(comparer => CustomSortComparer.Value = comparer)
                .AddTo(disposables);
        });
    }

    protected override void BeforeModelActivationHook(CompositeItemModel<EntityId> model)
    {
        base.BeforeModelActivationHook(model);

        // View conflicts command
        model.SubscribeToComponentAndTrack<FileConflictsComponents.ViewAction, FileConflictsTreeDataGridAdapter>(
            key: FileConflictsColumns.Actions.ViewComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.CommandViewConflicts.Subscribe((self, itemModel, component), static (_, state) =>
            {
                var (self, itemModel, component) = state;
                var conflicts = GetPriorityConflicts(self._connection, itemModel.Key).ToArray();
                self.MessageSubject.OnNext(new ViewConflictsMessage(itemModel.Key, conflicts));
            })
        );

        // Move up command
        model.SubscribeToComponentAndTrack<SharedComponents.IndexComponent, FileConflictsTreeDataGridAdapter>(
            key: FileConflictsColumns.IndexColumn.IndexComponentKey,
            state: this,
            factory: static (adapter, itemModel, component) => component.MoveUp.Subscribe((adapter, itemModel, component), static (_, tuple) =>
            {
                var (adapter, itemModel, _) = tuple;
                adapter.MessageSubject.OnNext(new MoveUpCommandPayload(itemModel));
            })
        );

        // Move down command
        model.SubscribeToComponentAndTrack<SharedComponents.IndexComponent, FileConflictsTreeDataGridAdapter>(
            key: FileConflictsColumns.IndexColumn.IndexComponentKey,
            state: this,
            factory: static (adapter, itemModel, component) => component.MoveDown.Subscribe((adapter, itemModel, component), static (_, tuple) =>
            {
                var (adapter, itemModel, _) = tuple;
                adapter.MessageSubject.OnNext(new MoveDownCommandPayload(itemModel));
            })
        );

        // IsActive styling
        model.SubscribeToComponentAndTrack<ValueComponent<bool>, FileConflictsTreeDataGridAdapter>(
            key: FileConflictsColumns.IsActiveComponentKey,
            state: this,
            factory: static (adapter, itemModel, component) => component.Value
                .Subscribe((adapter, itemModel, component),
                    static (_, tuple) =>
                    {
                        var (_, itemModel, component) = tuple;
                        itemModel.SetStyleFlag(FileConflictsColumns.IsActiveStyleTag, component.Value.Value);
                    }
                )
        );
    }

    protected override IObservable<IChangeSet<CompositeItemModel<EntityId>, EntityId>> GetRootsObservable(bool viewHierarchical)
    {
        return ObservePriorityGroups(_connection, _loadoutId).OnUI().TransformWithInlineUpdate(CreateItemModel, UpdateItemModel);
    }

    private CompositeItemModel<EntityId> CreateItemModel((EntityId, long, EntityId, EntityId, long, long) tuple)
    {
        var db = _connection.Db;
        var (groupPriorityId, index, previousId, nextId, numWinningFiles, numLosingFiles) = tuple;

        var groupPriority = LoadoutItemGroupPriority.Load(db, groupPriorityId);
        var loadoutGroup = groupPriority.Target;

        var itemModel = new CompositeItemModel<EntityId>(groupPriorityId);

        itemModel.AddOwned(SharedColumns.Name.NameComponentKey, loadoutGroup.AsLoadoutItem().Name,
            static text => new NameComponent(value: text));
        if (loadoutGroup.TryGetAsLibraryLinkedLoadoutItem(out var libraryLinkedLoadoutItem) &&
            libraryLinkedLoadoutItem.LibraryItem.TryGetAsNexusModsLibraryItem(out var nexusLibraryItem))
        {
            itemModel.AddOwned(SharedColumns.Name.ImageComponentKey,
                (Pipeline: _modPageThumbnailPipeline, Id: nexusLibraryItem.ModPageMetadataId),
                static source => ImageComponent.FromPipeline(source.Pipeline, source.Id, ImagePipelines.ModPageThumbnailFallback));
        }
        else
        {
            itemModel.AddOwned(SharedColumns.Name.ImageComponentKey, ImagePipelines.ModPageThumbnailFallback,
                static image => new ImageComponent(image));
        }

        AddCountsAndActions(itemModel, numWinningFiles, numLosingFiles);

        if (loadoutGroup.AsLoadoutItem().Parent.TryGetAsCollectionGroup(out var collection))
        {
            itemModel.AddOwned(LoadoutColumns.Collections.ComponentKey, collection.AsLoadoutItemGroup().AsLoadoutItem().Name,
                static text => new StringComponent(value: text));
        }

        AddNavigation(itemModel, (int)index, previousId, nextId);
        itemModel.AddOwned(FileConflictsColumns.IsActiveComponentKey, true, static enabled => new ValueComponent<bool>(enabled));
        return itemModel;
    }

    private static void AddCountsAndActions(CompositeItemModel<EntityId> model, long wins, long losses)
    {
        var counts = new FileConflictsComponents.NumConflicts(new ValueComponent<long>(wins), new ValueComponent<long>(losses));
        model.Track(counts.HasWinners);
        model.Track(counts.HasLosers);
        model.Track(counts.NumWinners);
        model.Track(counts.NumLosers);
        model.Add(FileConflictsColumns.ConflictsColumn.NumConflictsComponentKey, counts);
        var action = new FileConflictsComponents.ViewAction(hasConflicts: wins > 0 || losses > 0);
        model.Track(action.CommandViewConflicts);
        model.Track(action.HasConflicts);
        model.Add(FileConflictsColumns.Actions.ViewComponentKey, action);
    }

    private void AddNavigation(CompositeItemModel<EntityId> itemModel, int index, EntityId previousId, EntityId nextId)
    {
        var neighbourIds = new FileConflictsComponents.NeighbourIds(previousId, nextId);
        itemModel.Track(neighbourIds.Prev);
        itemModel.Track(neighbourIds.Next);
        itemModel.Add(FileConflictsColumns.IndexColumn.NeighbourIdsComponentKey, neighbourIds);

        var canExecuteMoveUp = _sortDirectionObservable.CombineLatest(neighbourIds.Prev, neighbourIds.Next, static (direction, previousId, nextId) => (direction, previousId, nextId) switch
        {
            (ListSortDirection.Ascending, previousId: { Value: > 0 }, _) => true,
            (ListSortDirection.Descending, _, nextId: { Value: > 0 }) => true,
            _ => false,
        });

        var canExecuteMoveDown = _sortDirectionObservable.CombineLatest(neighbourIds.Prev, neighbourIds.Next, static (direction, previousId, nextId) => (direction, previousId, nextId) switch
        {
            (ListSortDirection.Ascending, _, nextId: { Value: > 0 }) => true,
            (ListSortDirection.Descending, previousId: { Value: > 0 }, _) => true,
            _ => false,
        });

        itemModel.AddOwned(FileConflictsColumns.IndexColumn.IndexComponentKey, (index, canExecuteMoveUp, canExecuteMoveDown),
            static input => new SharedComponents.IndexComponent(
                new ValueComponent<int>(input.index),
                new ValueComponent<string>(input.index.Ordinalize(CultureInfo.CurrentCulture)),
                input.canExecuteMoveUp,
                input.canExecuteMoveDown));
        var column = itemModel.Get<SharedComponents.IndexComponent>(FileConflictsColumns.IndexColumn.IndexComponentKey);
        itemModel.Track(column.Index);
        itemModel.Track(column.DisplaySortIndexComponent);
    }

    private void UpdateItemModel(CompositeItemModel<EntityId> itemModel, (EntityId Id, long Index, EntityId Prev, EntityId Next, long NumWinningFiles, long NumLosingFiles) tuple)
    {
        var (_, index, previousId, nextId, numWinningFiles, numLosingFiles) = tuple;

        itemModel.Get<FileConflictsComponents.ViewAction>(FileConflictsColumns.Actions.ViewComponentKey).HasConflicts.Value = numWinningFiles > 0 || numLosingFiles > 0;

        var numConflicts = itemModel.Get<FileConflictsComponents.NumConflicts>(FileConflictsColumns.ConflictsColumn.NumConflictsComponentKey);
        numConflicts.NumWinners.Value.Value = numWinningFiles;
        numConflicts.NumLosers.Value.Value = numLosingFiles;

        var neighbourIds = itemModel.Get<FileConflictsComponents.NeighbourIds>(FileConflictsColumns.IndexColumn.NeighbourIdsComponentKey);
        neighbourIds.Prev.Value = previousId;
        neighbourIds.Next.Value = nextId;

        var indexComponent = itemModel.Get<SharedComponents.IndexComponent>(FileConflictsColumns.IndexColumn.IndexComponentKey);
        indexComponent.Index.Value.Value = (int)index;
        indexComponent.DisplaySortIndexComponent.Value.Value = ((int)index).Ordinalize(CultureInfo.CurrentCulture);
    }

    internal static IEnumerable<Conflict> GetPriorityConflicts(IConnection connection, EntityId priorityId)
    {
        var rows = connection.Query<(EntityId Winner, EntityId Loser, bool WinnerUnranked, bool LoserUnranked)>(
            $"""
             SELECT Winner.LoadoutItemId, losers."unnest".LoadoutItemId,
                    Winner.PriorityId IS NULL, losers."unnest".PriorityId IS NULL
             FROM synchronizer.ConflictingPaths({connection}) conflicting_path
             CROSS JOIN unnest(conflicting_path.Losers) losers
             WHERE len(list_filter(conflicting_path.Conflicts, x -> x.PriorityId = {priorityId})) > 0;
             """
        );
        var db = connection.Db;
        var files = new Dictionary<EntityId, FileConflictParticipant?>();
        foreach (var row in rows)
        {
            var winner = Participant(row.Winner, row.WinnerUnranked);
            var loser = Participant(row.Loser, row.LoserUnranked);
            if (winner != null && loser != null) yield return new Conflict(winner, loser);
        }

        FileConflictParticipant? Participant(EntityId file, bool unranked)
        {
            if (!files.TryGetValue(file, out var value))
                files.Add(file, value = FileConflictParticipant.Read(db, file, unranked));
            return value;
        }
    }

    private static IObservable<IChangeSet<(EntityId Id, long Index, EntityId Prev, EntityId Next, long NumWinningFiles, long NumLosingFiles), EntityId>> ObservePriorityGroups(IConnection connection, LoadoutId loadoutId)
    {
        return connection.Query<(EntityId Id, long, EntityId, EntityId, long, long)>(
            $"""
             SELECT Id, Index, Prev, Next, len(WinningFiles), len(LosingFiles)
             FROM
               synchronizer.PriorityGroups({connection})
             WHERE Loadout = {loadoutId};
             """
        ).ObserveWhileSubscribed(tuple => tuple.Id);
    }

    protected override IColumn<CompositeItemModel<EntityId>>[] CreateColumns(bool viewHierarchical)
    {
        var indexColumn = ColumnCreator.Create<EntityId, FileConflictsColumns.IndexColumn>(canUserSortColumn: false, canUserResizeColumn: false);

        return
        [
            ITreeDataGridItemModel<CompositeItemModel<EntityId>, EntityId>.CreateExpanderColumn(indexColumn),
            ColumnCreator.Create<EntityId, SharedColumns.Name>(canUserSortColumn: false),
            ColumnCreator.Create<EntityId, FileConflictsColumns.ConflictsColumn>(canUserSortColumn: false),
            ColumnCreator.Create<EntityId, LoadoutColumns.Collections>(canUserSortColumn: false),
            ColumnCreator.Create<EntityId, FileConflictsColumns.Actions>(canUserSortColumn: false),
        ];
    }

    private bool _isDisposed;
    protected override void Dispose(bool disposing)
    {
        if (!_isDisposed)
        {
            if (disposing)
            {
                _activationDisposable.Dispose();
                MessageSubject.Dispose();
            }

            _isDisposed = true;
        }

        base.Dispose(disposing);
    }
}
