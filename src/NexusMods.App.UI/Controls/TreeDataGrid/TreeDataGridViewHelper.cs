using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.ReactiveUI;
using NexusMods.App.UI.Settings;
using NexusMods.UI.Sdk;
using R3;
using ReactiveUI;

namespace NexusMods.App.UI.Controls;

public static class TreeDataGridViewHelper
{
    /// <summary>
    /// Sets up the <see cref="TreeDataGridAdapter{TModel, TKey}"/> for the current view.
    /// </summary>
    public static void SetupTreeDataGridAdapter<TView, TViewModel, TItemModel, TKey>(
        TView view,
        Avalonia.Controls.TreeDataGrid treeDataGrid,
        Func<TViewModel, TreeDataGridAdapter<TItemModel, TKey>?> getAdapter,
        bool enableDragAndDrop = false)
        where TView : ReactiveUserControl<TViewModel>
        where TViewModel : class, IViewModelInterface
        where TItemModel : class, ITreeDataGridItemModel<TItemModel, TKey>
        where TKey : notnull
    {
        treeDataGrid.ElementFactory = new CustomElementFactory();

        if (enableDragAndDrop) treeDataGrid.AutoDragDropRows = true;

        // A view can be shown before its file list is ready and can outlive its model.
        // Resolve on each event so a reused grid never acts on the preceding view model.
        TreeDataGridAdapter<TItemModel, TKey>? CurrentAdapter()
        {
            if (view.ViewModel is not { } model) return null;
            return getAdapter(model) is { IsDisposed: false } adapter ? adapter : null;
        }

        view.WhenActivated(disposables =>
        {
            // Activation and deactivation of models
            var activate = Observable.FromEventHandler<TreeDataGridRowEventArgs>(
                addHandler: handler => treeDataGrid.RowPrepared += handler,
                removeHandler: handler => treeDataGrid.RowPrepared -= handler
            ).Select(static tuple => (tuple.e.Row.Model, true));

            var deactivate = Observable.FromEventHandler<TreeDataGridRowEventArgs>(
                addHandler: handler => treeDataGrid.RowClearing += handler,
                removeHandler: handler => treeDataGrid.RowClearing -= handler
            ).Select(static tuple => (tuple.e.Row.Model, false));

            deactivate.Merge(activate)
                .Where(static tuple => tuple.Model is TItemModel)
                .Select(static tuple => ((tuple.Model as TItemModel)!, tuple.Item2))
                .Subscribe(tuple => CurrentAdapter()?.ModelActivationSubject.OnNext(tuple))
                .AddTo(disposables);

            // Drag & Drop support
            if (enableDragAndDrop)
            {
                Observable.FromEventHandler<TreeDataGridRowDragStartedEventArgs>(
                        addHandler: handler => treeDataGrid.RowDragStarted += handler,
                        removeHandler: handler => treeDataGrid.RowDragStarted -= handler)
                    .Subscribe(eventArgs => CurrentAdapter()?.OnRowDragStarted(eventArgs.sender, eventArgs.e))
                    .AddTo(disposables);

                Observable.FromEventHandler<TreeDataGridRowDragEventArgs>(
                        addHandler: handler => treeDataGrid.RowDragOver += handler,
                        removeHandler: handler => treeDataGrid.RowDragOver -= handler)
                    .Subscribe(eventArgs => CurrentAdapter()?.OnRowDragOver(eventArgs.sender, eventArgs.e))
                    .AddTo(disposables);

                Observable.FromEventHandler<TreeDataGridRowDragEventArgs>(
                        addHandler: handler => treeDataGrid.RowDrop += handler,
                        removeHandler: handler => treeDataGrid.RowDrop -= handler)
                    .Subscribe(eventArgs => CurrentAdapter()?.OnRowDrop(eventArgs.sender, eventArgs.e))
                    .AddTo(disposables);
            }

            // CTRL + A support
            Observable.FromEventHandler<KeyEventArgs>(
                addHandler: handler => treeDataGrid.KeyDown += handler,
                removeHandler: handler => treeDataGrid.KeyDown -= handler)
                .Where(static input => input.e.Key == Key.A && input.e.KeyModifiers.HasFlag(KeyModifiers.Control))
                .Subscribe(eventArgs =>
                {
                    if (CurrentAdapter() is not { } adapter) return;
                    adapter.SelectAll();
                    eventArgs.e.Handled = true;
                })
                .AddTo(disposables);

            Disposable.Create(() =>
            {
                if (CurrentAdapter() is not { SortingOptions.UseSortingStatePersistence: true } adapter) return;
                if (GetSortingState(treeDataGrid) is { } state)
                    adapter.PersistSortingState(state);
            }).AddTo(disposables);
        });
    }


    private static TreeDataGridSortingStateSettings? GetSortingState(Avalonia.Controls.TreeDataGrid treeDataGrid)
    {
        var sortedColumn = treeDataGrid.Columns?.FirstOrDefault(col => col.SortDirection != null);
        if (sortedColumn?.Tag is not string tag)
        {
            return null;
        }

        var state = new TreeDataGridSortingStateSettings
        {
            SortedColumnKey = tag,
            SortDirection = sortedColumn.SortDirection,
        };
        return state;
    }
}
