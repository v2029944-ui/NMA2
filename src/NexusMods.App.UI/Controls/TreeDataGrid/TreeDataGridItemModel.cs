using System.Diagnostics;
using System.Reactive.Linq;
using Avalonia.Controls.Models.TreeDataGrid;
using DynamicData;
using JetBrains.Annotations;
using NexusMods.UI.Sdk;
using ObservableCollections;
using R3;
using Observable = System.Reactive.Linq.Observable;

namespace NexusMods.App.UI.Controls;

[PublicAPI]
public interface ITreeDataGridItemModel : IReactiveR3Object
{
    ReactiveProperty<bool> IsSelected { get; }
}

/// <summary>
/// Base class for models of <see cref="Avalonia.Controls.TreeDataGrid"/> items.
/// </summary>
public class TreeDataGridItemModel : ReactiveR3Object, ITreeDataGridItemModel
{
    public ReactiveProperty<bool> IsSelected { get; } = new(value: false);

    // Reuse these sources for rows whose child count cannot change in place.
    internal static readonly IObservable<bool> AlwaysHasChildren = Observable.Return(true);
    internal static readonly IObservable<bool> NeverHasChildren = Observable.Return(false);
}

public interface ITreeDataGridItemModel<out TModel, TKey> : ITreeDataGridItemModel
    where TModel : class, ITreeDataGridItemModel<TModel, TKey>
    where TKey : notnull
{
    IReadOnlyBindableReactiveProperty<bool> HasChildren { get; }

    IEnumerable<TModel> Children { get; }

    bool IsExpanded { get; [UsedImplicitly] set; }

    public IEnumerable<TModel> InitAndGetChildren();
    public static HierarchicalExpanderColumn<TModel> CreateExpanderColumn(IColumn<TModel> innerColumn)
    {
        return new HierarchicalExpanderColumn<TModel>(
            inner: innerColumn,
            childSelector: static model => model.Children,
            hasChildrenSelector: static model => model.HasChildren.Value,
            isExpandedSelector: static model => model.IsExpanded
        );
    }
}

/// <summary>
/// Generic variant of <see cref="TreeDataGridItemModel"/>.
/// </summary>
public class TreeDataGridItemModel<TModel, TKey> : TreeDataGridItemModel, ITreeDataGridItemModel<TModel, TKey>
    where TModel : class, ITreeDataGridItemModel<TModel, TKey>
    where TKey : notnull
{
    public IObservable<bool> HasChildrenObservable { get; init; }

    private readonly BindableReactiveProperty<bool> _hasChildren = new();
    public IReadOnlyBindableReactiveProperty<bool> HasChildren => _hasChildren;

    public IObservable<IChangeSet<TModel, TKey>> ChildrenObservable { get; init; }

    private ChildRows? _children;
    private bool _hasActivated;

    [DebuggerBrowsable(state: DebuggerBrowsableState.Never)]
    public IEnumerable<TModel> Children => InitAndGetChildren();

    /// <summary>
    /// TreeDataGrid reads Children before setting IsExpanded. Keep the same live view across
    /// collapses and reactivation so that selections continue to refer to the same rows.
    /// </summary>
    public IEnumerable<TModel> InitAndGetChildren()
    {
        // Clearing the list on disposal can cause the grid to query it again.
        if (_isDisposed) return [];

        var children = _children ??= new ChildRows();
        if (_hasActivated) children.Connect(ChildrenObservable);
        return children.View;
    }

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set => RaiseAndSetIfChanged(ref _isExpanded, value);
    }

    private readonly IDisposable _modelActivationDisposable;

    protected TreeDataGridItemModel(IObservable<bool>? hasChildrenObservable = null,
        IObservable<IChangeSet<TModel, TKey>>? childrenObservable = null)
    {
        HasChildrenObservable = hasChildrenObservable ?? NeverHasChildren;
        ChildrenObservable = childrenObservable ?? Observable.Empty<IChangeSet<TModel, TKey>>();

        _modelActivationDisposable = WhenModelActivated(this, static (model, disposables) =>
        {
            // NOTE(erri120): TreeDataGrid uses `HasChildren` to show/hide the expander.
            if (ReferenceEquals(model.HasChildrenObservable, AlwaysHasChildren))
                model._hasChildren.Value = true;
            else if (!ReferenceEquals(model.HasChildrenObservable, NeverHasChildren))
                model.HasChildrenObservable
                    .OnUI()
                    .SubscribeWithErrorLogging(hasChildren => model._hasChildren.Value = hasChildren)
                    .AddTo(disposables);

            model._hasActivated = true;
            model._children?.Connect(model.ChildrenObservable);
        });
    }

    private sealed class ChildRows : IDisposable
    {
        private readonly ObservableList<TModel> _items = [];
        private readonly SerialDisposable _subscription = new();
        private bool _connected;

        public NotifyCollectionChangedSynchronizedViewList<TModel> View { get; }

        public ChildRows() => View = _items.ToNotifyCollectionChanged();

        public void Connect(IObservable<IChangeSet<TModel, TKey>> source)
        {
            if (_connected) return;

            // The initial change set may immediately cause the grid to query Children again.
            _connected = true;
            _subscription.Disposable = source
                .OnUI()
                .Do(_items.ApplyChanges)
                .DisposeMany()
                .SubscribeWithErrorLogging();
        }

        public void Dispose()
        {
            _subscription.Dispose();
            _items.Clear();
            View.Dispose();
        }
    }

    private bool _isDisposed;
    protected override void Dispose(bool disposing)
    {
        if (!_isDisposed)
        {
            _isDisposed = true;
            if (disposing)
            {
                _modelActivationDisposable.Dispose();
                _children?.Dispose();
                _hasChildren.Dispose();
                IsSelected.Dispose();
            }

            _children = null;
        }

        base.Dispose(disposing);
    }

    [MustDisposeResource]
    protected static IDisposable WhenModelActivated<TItemModel>(TItemModel model, Action<TItemModel, CompositeDisposable> block)
        where TItemModel : ITreeDataGridItemModel
    {
        return model.WhenActivated(block);
    }
}
