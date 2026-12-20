using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Controls;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Extensions;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.UI.Sdk;
using R3;
using ReactiveUI;

namespace NexusMods.App.UI.Pages.Sorting;

public partial class FileConflictsView : R3UserControl<IFileConflictsViewModel>
{
    public FileConflictsView()
    {
        InitializeComponent();
        FileConflictsTreeDataGrid.AddHandler(KeyDownEvent, PriorityKeyDown, RoutingStrategies.Tunnel);

        TreeDataGridViewHelper.SetupTreeDataGridAdapter<FileConflictsView, IFileConflictsViewModel, CompositeItemModel<EntityId>, EntityId>(
            this,
            FileConflictsTreeDataGrid,
            vm => vm.TreeDataGridAdapter,
            enableDragAndDrop: true);

        this.WhenActivated(disposables =>
        {
            // TreeDataGrid Source
            this.OneWayR3Bind(view => view.BindableViewModel, vm => vm.TreeDataGridAdapter.Source,
                    static (view, source) => view.FileConflictsTreeDataGrid.Source = source)
                .AddTo(disposables);

            // Empty state
            this.OneWayR3Bind(view => view.BindableViewModel, vm => vm.TreeDataGridAdapter.IsSourceEmpty,
                    static (view, isSourceEmpty) => view.EmptyState.IsActive = isSourceEmpty)
                .AddTo(disposables);

            this.OneWayR3Bind(view => view.BindableViewModel, vm => vm.CanUndoPriorityChange,
                    static (view, available) => view.UndoPriority.IsEnabled = available)
                .AddTo(disposables);
            this.OneWayR3Bind(view => view.BindableViewModel, vm => vm.PriorityStatus,
                    static (view, status) => view.PriorityStatus.Text = status)
                .AddTo(disposables);

            // Trophy bar
            this.OneWayR3Bind(view => view.BindableViewModel, vm => vm.SortDirectionCurrent,
                    static (view, sortDirection) =>
                    {
                        var isAscending = sortDirection == ListSortDirection.Ascending;

                        DockPanel.SetDock(view.TrophyIcon, isAscending ? Dock.Bottom : Dock.Top);

                        // not used anymore for styling but leaving these in just in case
                        view.TrophyBarDockPanel.Classes.ToggleIf("IsWinnerTop", !isAscending);
                        view.TrophyBarDockPanel.Classes.ToggleIf("IsWinnerBottom", isAscending);

                        view.ArrowUpIcon.IsVisible = !isAscending;
                        view.ArrowDownIcon.IsVisible = isAscending;
                    })
                .AddTo(disposables);



        });
    }

    private void UndoClick(object? sender, RoutedEventArgs args)
    {
        if (BindableViewModel.Value is { } model) UiOperation.Run(this, model.UndoPriorityChangeAsync);
    }

    private void PriorityKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || BindableViewModel.Value is not { } model) return;
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z && model.CanUndoPriorityChange.Value)
        {
            e.Handled = true;
            UiOperation.Run(this, model.UndoPriorityChangeAsync);
            return;
        }
        if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Up or Key.Down)) return;
        var selected = model.TreeDataGridAdapter.SelectedModels;
        if (selected is not { Count: 1 }) return;
        var index = selected.Single().Get<SharedComponents.IndexComponent>(FileConflictsColumns.IndexColumn.IndexComponentKey);
        ICommand command = e.Key == Key.Up ? index.MoveUp : index.MoveDown;
        if (!command.CanExecute(Unit.Default)) return;
        e.Handled = true;
        command.Execute(Unit.Default);
    }
}

