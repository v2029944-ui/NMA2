using System.Reactive.Concurrency;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Controls.Selection;
using DynamicData;
using NexusMods.App.UI.Extensions;
using ObservableCollections;
using R3;
using System.Reactive.Linq;
using Avalonia.Input;
using System.Diagnostics;
using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Controls.Filters;
using NexusMods.App.UI.Settings;
using NexusMods.Sdk.Settings;
using NexusMods.UI.Sdk;
using static NexusMods.App.UI.Controls.Filters.Filter;

namespace NexusMods.App.UI.Controls;

/// <summary>
/// Adapter class for working with <see cref="TreeDataGrid"/>.
/// </summary>
public abstract class TreeDataGridAdapter<TModel, TKey> : ReactiveR3Object, ISearchableTreeDataGridAdapter
    where TModel : class, ITreeDataGridItemModel<TModel, TKey>
    where TKey : notnull
{
    public Subject<(TModel model, bool isActivating)> ModelActivationSubject { get; } = new();

    public Subject<(TModel[] sourceModels, TreeDataGridRowDragStartedEventArgs e)> RowDragStartedSubject { get; } = new();
    public Subject<(TModel[] sourceModels, TModel target, TreeDataGridRowDragEventArgs e)> RowDragOverSubject { get; } = new();
    public Subject<(TModel[] sourceModels, TModel target, Optional<TModel> nextTarget, Optional<TModel> prevTarget, TreeDataGridRowDragEventArgs e)> RowDropSubject { get; } = new();

    private TreeDataGridRowSelectionModel<TModel>? _selectionModel;
    private IChangeSet<TModel, TKey>? _snapshotEnd;
    public BindableReactiveProperty<ITreeDataGridSource<TModel>> Source { get; } = new();
    public BindableReactiveProperty<bool> ViewHierarchical { get; } = new(value: true);
    public BindableReactiveProperty<bool> IsSourceEmpty { get; } = new(value: true);
    internal BindableReactiveProperty<bool> HasSnapshot { get; } = new(value: false);
    internal BindableReactiveProperty<bool> ReadFailed { get; } = new(value: false);
    internal BindableReactiveProperty<bool> ShowEmptyState { get; } = new(value: false);
    public BindableReactiveProperty<int> SourceCount { get; } = new(value: 0);
    public BindableReactiveProperty<IComparer<TModel>?> CustomSortComparer { get; } = new(value: null);
    public ObservableHashSet<TModel> SelectedModels { get; private set; } = [];
    public ReactiveProperty<Filter> Filter { get; } = new(value: NoFilter.Instance);
    public TreeDataGridSortingOptions SortingOptions { get; }
    protected ObservableList<TModel> Roots { get; private set; } = [];
    protected ISettingsManager SettingsManager { get; }
    private ISynchronizedView<TModel, TModel> RootsView { get; }
    private INotifyCollectionChangedSynchronizedViewList<TModel> RootsCollectionChangedView { get; }

    private readonly IDisposable _activationDisposable;
    private readonly SerialDisposable _selectionModelsSerialDisposable = new();


    protected TreeDataGridAdapter(IServiceProvider serviceProvider, TreeDataGridSortingOptions? sortingOptions = null,
        bool yieldToInput = false)
    {
        SettingsManager = serviceProvider.GetRequiredService<ISettingsManager>();
        SortingOptions = sortingOptions ?? TreeDataGridSortingOptions.DefaultOptions;
        RootsView = Roots.CreateView(static kv => kv);
        RootsCollectionChangedView = RootsView.ToNotifyCollectionChanged();

        // A burst of root changes must not run all activations inline. Keep each change set
        // atomic, but let the dispatcher process input and rendering between batches.
        IScheduler scheduler = yieldToInput
            ? new SynchronizationContextScheduler(new AvaloniaSynchronizationContext(DispatcherPriority.Background), alwaysPost: true)
            : ReactiveUI.RxApp.MainThreadScheduler;

        _activationDisposable = this.WhenActivated(scheduler,
            static (self, target, disposables) => self.ConnectGrid(target, disposables));
    }

    private void ConnectGrid(IScheduler scheduler, CompositeDisposable disposables)
    {
        Filter.Subscribe(this, static (filter, self) => self.ApplyFilter(filter)).AddTo(disposables);
        Roots.ObserveCountChanged(notifyCurrentCount: true)
            .Subscribe(this, static (count, self) =>
            {
                self.SourceCount.Value = count;
                self.IsSourceEmpty.Value = self._snapshotEnd is not null || count == 0;
            }).AddTo(disposables);

        ModelActivationSubject.Subscribe(this, static (input, self) =>
            self.SetRowVisible(input.model, input.isActivating)).AddTo(disposables);

        ViewHierarchical.AsObservable()
            .ObserveOnUIThreadDispatcher()
            .Do(this, static (hierarchical, self) => self.ResetSource(hierarchical))
            .Select((Grid: this, Scheduler: scheduler), static (hierarchical, state) => state.Grid
                .GetRootsObservable(hierarchical)
                .ObserveOn(state.Scheduler)
                .Do(state.Grid.ApplyRootChanges, _ => state.Grid.ReportReadFailure())
                .DisposeMany()
                .ToObservable()
                .Select(hierarchical, static (_, mode) => mode))
            .Switch()
            .Subscribe()
            .AddTo(disposables);

        CustomSortComparer.AsObservable()
            .ObserveOnUIThreadDispatcher()
            .Subscribe(this, static (comparer, self) =>
            {
                if (comparer is not null) self.Roots.Sort(comparer);
            }).AddTo(disposables);

        disposables.Add(Disposable.Create(this, static self =>
        {
            self._selectionModelsSerialDisposable.Disposable = null;
            self.ClearRoots();
        }));
    }

    private void SetRowVisible(TModel model, bool visible)
    {
        Debug.Assert(!model.IsDisposed);
        if (model.IsDisposed) return;
        if (model is CompositeItemModel<TKey> row)
        {
            if (visible && !row.RowCommandsBound)
            {
                BindRowCommands(model);
                row.RowCommandsBound = true;
            }
            if (row.TryGet<ImageComponent>(SharedColumns.Name.ImageComponentKey, out var image))
                image.SetRowVisible(visible);
        }

        // Root rows are already active. Child rows activate on their first realization.
        if (visible && !model.IsActivated)
        {
            BeforeModelActivationHook(model);
            model.Activate();
        }
    }

    // The original error still travels through the subscription to the error
    // handler. Do not leave an in-progress indicator or actionable partial rows.
    private void ReportReadFailure()
    {
        ClearRoots();
        ReadFailed.Value = true;
    }

    private void ClearRoots()
    {
        ReadFailed.Value = false;
        _snapshotEnd = null;
        HasSnapshot.Value = false;
        ShowEmptyState.Value = false;
        _selectionModel?.Clear();
        SelectedModels.Clear();
        foreach (var root in Roots) root.Dispose();
        Roots.Clear();
        SourceCount.Value = 0;
        IsSourceEmpty.Value = true;
    }

    private void ResetSource(bool hierarchical)
    {
        ClearRoots();
        var (source, selection, changes, resets) = CreateSource(RootsCollectionChangedView, hierarchical);
        _selectionModel = selection;
        var onReset = resets.Subscribe(this, static (_, self) =>
        {
            foreach (var item in self.SelectedModels)
            {
                if (!item.IsDisposed) item.IsSelected.Value = false;
            }
            self.SelectedModels.Clear();
        });
        var onChange = changes.Subscribe(this, static (e, self) =>
        {
            self.SelectedModels.RemoveRange(e.DeselectedItems.NotNull());
            foreach (var item in e.DeselectedItems)
            {
                if (item is not null && !item.IsDisposed) item.IsSelected.Value = false;
            }
            self.SelectedModels.AddRange(e.SelectedItems.NotNull());
            foreach (var item in e.SelectedItems)
            {
                if (item is null) continue;
                Debug.Assert(!item.IsDisposed);
                if (!item.IsDisposed) item.IsSelected.Value = true;
            }
        });
        _selectionModelsSerialDisposable.Disposable = Disposable.Combine(onReset, onChange);
        Source.Value = source;
    }

    // Producers with multiple asynchronous inputs opt in. The empty batch belongs
    // to this read only. Ordinary empty batches must not reveal partial counts.
    private protected IObservable<IChangeSet<TModel, TKey>> ReadSnapshot(
        Func<GridSources, IObservable<IChangeSet<TModel, TKey>>> create)
    {
        _snapshotEnd = new ChangeSet<TModel, TKey>();
        return GridSources.Observe(create, _snapshotEnd);
    }

    private void ApplyRootChanges(IChangeSet<TModel, TKey> changes)
    {
        // Components must have their initial values before rows become visible.
        foreach (var change in changes)
        {
            if (change.Reason is not (ChangeReason.Add or ChangeReason.Update)) continue;
            Debug.Assert(!change.Current.IsDisposed);
            if (change.Current.IsDisposed) continue;
            BeforeModelActivationHook(change.Current);
            change.Current.Activate();
        }

        // Append batches can notify once. Indexed adds and mixed changes must keep
        // exact ordering, removals and replacements.
        if (changes.Count > 1 && changes.Adds == changes.Count &&
            changes.All(static change => change.CurrentIndex < 0))
            Roots.AddRange(changes.Select(static change => change.Current));
        else
            Roots.ApplyChanges(changes);

        if (CustomSortComparer.Value is { } comparer && changes.Count > 0) Roots.Sort(comparer);
        if (_snapshotEnd is not null && !ReferenceEquals(changes, _snapshotEnd)) return;
        _snapshotEnd = null;
        IsSourceEmpty.Value = Roots.Count == 0;
        ShowEmptyState.Value = Roots.Count == 0;
        HasSnapshot.Value = true;
    }

    public void ClearSelection() => _selectionModel?.Clear();

    public void SelectAll()
    {
        if (_selectionModel is null || _snapshotEnd is not null) return;

        _selectionModel.BeginBatchUpdate();
        using (Disposable.Create(() => _selectionModel.EndBatchUpdate()))
        {
            _selectionModel.Clear();
            for (var i = 0; i < Roots.Count; i++)
            {
                _selectionModel.Select(new IndexPath(i));
            }
        }
    }

    /// <summary>
    /// Called when a row drag operation is started.
    /// This is only called if <see cref="TreeDataGridViewHelper.SetupTreeDataGridAdapter"/> enableDragAndDrop parameter is set to true.
    /// </summary>
    public virtual void OnRowDragStarted(object? sender, TreeDataGridRowDragStartedEventArgs e)
    {
        var sourceModels = e.Models.OfType<TModel>().ToArray();
        if (sourceModels.Length == 0)
        {
            return;
        }
        RowDragStartedSubject.OnNext((sourceModels, e));
    }

    public virtual void OnRowDragOver(object? sender, TreeDataGridRowDragEventArgs e)
    {
        // extract the target model from the event args
        if (e.TargetRow.Model is not TModel targetModel) return;

        // extract the source models from the event args
        var dataObject = e.Inner.Data as DataObject;
        if (dataObject?.Get("TreeDataGridDragInfo") is not DragInfo dragInfo) return;

        var source = dragInfo.Source;
        var indices = dragInfo.Indexes;

        var sourceModels = new List<TModel>();

        foreach (var modelIndex in indices)
        {
            var rowIndex = source.Rows.ModelIndexToRowIndex(modelIndex);
            var row = source.Rows[rowIndex];
            if (row.Model is not TModel model) continue;
            sourceModels.Add(model);
        }

        RowDragOverSubject.OnNext((sourceModels.ToArray(), targetModel, e));
    }

    /// <summary>
    /// Called when one or more dragged rows are dropped.
    /// This is only called if <see cref="TreeDataGridViewHelper.SetupTreeDataGridAdapter"/> enableDragAndDrop parameter is set to true.
    /// </summary>
    public virtual void OnRowDrop(object? sender, TreeDataGridRowDragEventArgs e)
    {
        // NOTE(Al12rs): This is important in case the source is read-only, otherwise TreeDataGrid will attempt to
        // move the items, updating the source collection, throwing an exception in the process.
        e.Handled = true;

        // extract the target model from the event args
        if (e.TargetRow.Model is not TModel targetModel) return;

        // extract the source models from the event args
        var dataObject = e.Inner.Data as DataObject;
        if (dataObject?.Get("TreeDataGridDragInfo") is not DragInfo dragInfo) return;

        var source = dragInfo.Source;
        var indices = dragInfo.Indexes;

        var targetRowIndex = e.TargetRow.RowIndex;
        var nextTargetIndex = targetRowIndex + 1;
        var prevTargetIndex = targetRowIndex - 1;

        var nextTargetModel = nextTargetIndex < 0 || nextTargetIndex >= source.Rows.Count ? Optional<TModel>.None : Optional<object>.Create(source.Rows[nextTargetIndex].Model).Convert(x => Optional<TModel>.Create(x as TModel));
        var prevTargetModel = prevTargetIndex < 0 || prevTargetIndex >= source.Rows.Count ? Optional<TModel>.None : Optional<object>.Create(source.Rows[prevTargetIndex].Model).Convert(x => Optional<TModel>.Create(x as TModel));

        var sourceModels = new List<TModel>();

        foreach (var modelIndex in indices)
        {
            var rowIndex = source.Rows.ModelIndexToRowIndex(modelIndex);
            var row = source.Rows[rowIndex];
            if (row.Model is not TModel model) continue;
            sourceModels.Add(model);
        }

        RowDropSubject.OnNext((sourceModels.ToArray(), targetModel, nextTargetModel, prevTargetModel, e));
    }

    public virtual void PersistSortingState(TreeDataGridSortingStateSettings sortingState)
    {
        if (!SortingOptions.UseSortingStatePersistence) return;
        SettingsManager.Set(sortingState, SortingOptions.SettingsScopeKey);
    }

    public virtual TreeDataGridSortingStateSettings? LoadSortingState()
    {
        if (!SortingOptions.UseSortingStatePersistence) return null;

        if (!SettingsManager.TryGet<TreeDataGridSortingStateSettings>(out var savedState, SortingOptions.SettingsScopeKey)
            || SortingOptions.DefaultSortingState is not null && SortingOptions.DefaultSortingState.SchemaRevision > savedState.SchemaRevision)
            return SortingOptions.DefaultSortingState;

        return savedState;
    }

    private static (TreeDataGridRowSelectionModel<TModel> selection, Observable<TreeSelectionModelSelectionChangedEventArgs<TModel>> selectionObservable, Observable<TreeSelectionModelSourceResetEventArgs> resetObservable) CreateSelection(ITreeDataGridSource<TModel> source)
    {
        var selection = new TreeDataGridRowSelectionModel<TModel>(source)
        {
            SingleSelect = false,
        };

        var selectionObservable = R3.Observable.FromEventHandler<TreeSelectionModelSelectionChangedEventArgs<TModel>>(
            addHandler: handler => selection.SelectionChanged += handler,
            removeHandler: handler => selection.SelectionChanged -= handler
        ).Select(tuple => tuple.e);

        var resetObservable = R3.Observable.FromEventHandler<TreeSelectionModelSourceResetEventArgs>(
            addHandler: handler => selection.SourceReset += handler,
            removeHandler: handler => selection.SourceReset -= handler
        ).Select(tuple => tuple.e);

        return (selection, selectionObservable, resetObservable);
    }

    private (ITreeDataGridSource<TModel> source, TreeDataGridRowSelectionModel<TModel> selection, Observable<TreeSelectionModelSelectionChangedEventArgs<TModel>> selectionObservable, Observable<TreeSelectionModelSourceResetEventArgs> resetObservable) CreateSource(IEnumerable<TModel> models, bool createHierarchicalSource)
    {
        if (createHierarchicalSource)
        {
            var source = new HierarchicalTreeDataGridSource<TModel>(models);
            var (selection, selectionObservable, resetObservable) = CreateSelection(source);
            source.Selection = selection;

            var columns = CreateColumns(viewHierarchical: createHierarchicalSource);
            source.Columns.AddRange(columns);
            // Note(Al12rs): While this sets the state of the columns correctly, TreeDataGrid doesn't actually sort the data once it gets added
            LoadAndApplySortingState(source, columns);

            return (source, selection, selectionObservable, resetObservable);
        }
        else
        {
            var source = new FlatTreeDataGridSource<TModel>(models);
            var (selection, selectionObservable, resetObservable) = CreateSelection(source);
            source.Selection = selection;

            var columns = CreateColumns(viewHierarchical: createHierarchicalSource);
            source.Columns.AddRange(columns);
            // Note(Al12rs): While this sets the state of the columns correctly, TreeDataGrid doesn't actually sort the data once it gets added
            LoadAndApplySortingState(source, columns);

            return (source, selection, selectionObservable, resetObservable);
        }
    }

    protected virtual void BeforeModelActivationHook(TModel model) { }

    /// <summary>
    /// Wire button commands on first display. A recycled row can be shown many times, but
    /// its command subscriptions belong to the model and are disposed with it.
    /// </summary>
    protected virtual void BindRowCommands(TModel model) { }

    protected abstract IObservable<IChangeSet<TModel, TKey>> GetRootsObservable(bool viewHierarchical);
    protected abstract IColumn<TModel>[] CreateColumns(bool viewHierarchical);


    public void LoadAndApplySortingState(ITreeDataGridSource<TModel> source, IColumn<TModel>[] columns)
    {
        if (!SortingOptions.UseSortingStatePersistence) return;

        var savedState = LoadSortingState();
        if (savedState is { SortedColumnKey: not null, SortDirection: not null })
        {
            var columnToSort = columns.FirstOrDefault(col => savedState.SortedColumnKey?.Equals(col.Tag) is true);
            if (columnToSort is not null)
            {
                source.SortBy(columnToSort, savedState.SortDirection.Value);
            }
        }
    }

    /// <summary>
    /// Applies the given filter to the <see cref="RootsView"/>.
    /// </summary>
    /// <param name="filter">The filter to apply</param>
    protected void ApplyFilter(Filter filter)
    {
        // Reset any existing filters first
        RootsView.ResetFilter();

        if (filter is NoFilter) return;
        if (typeof(TModel) != typeof(CompositeItemModel<TKey>)) throw new NotSupportedException($"Filtering is only supported on composite item models and not {typeof(TModel)}");

        var filterInstance = new SynchronizedViewFilter<TModel, TModel>((model, _) =>
        {
            if (model is CompositeItemModel<TKey> compositeModel)
                return filter.MatchesRow(compositeModel);
            return filter is NoFilter;
        });

        RootsView.AttachFilter(filterInstance);
    }

    private bool _isDisposed;
    protected override void Dispose(bool disposing)
    {
        if (!_isDisposed)
        {
            if (disposing)
            {
                Disposable.Dispose(_activationDisposable, RootsView, RootsCollectionChangedView, _selectionModelsSerialDisposable, ModelActivationSubject);
            }

            Roots = null!;
            SelectedModels = null!;
            _isDisposed = true;
        }

        base.Dispose(disposing);
    }
}

public interface ISearchableTreeDataGridAdapter
{
    public ReactiveProperty<Filter> Filter { get; }
}
