using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.ReactiveUI;
using Avalonia.Threading;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages.LoadoutGroupFilesPage;
using NexusMods.App.UI.Pages.Sorting;
using NexusMods.Sdk.Games;
using NexusMods.UI.Tests.Framework;
using NSubstitute;
using ReactiveUI;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ActiveGridTests(AvaloniaApp app)
{
    private sealed class FilePage : ReactiveUserControl<ILoadoutGroupFilesViewModel> { }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ClosingVisibleSortPagesWithoutAModel(bool conflicts) => OnUi(() =>
    {
        UserControl page = conflicts ? new FileConflictsView() : new LoadOrderView();
        Show(page, () =>
        {
            var name = conflicts ? "FileConflictsTreeDataGrid" : "SortOrderTreeDataGrid";
            var grid = page.FindControl<TreeDataGrid>(name);
            Assert.NotNull(grid);
            Assert.True(grid.AutoDragDropRows);
            Assert.Null(page.DataContext);
        });
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task SelectAllAfterTheModelOrAdapterIsCleared(bool removeModel) => OnUi(() =>
    {
        var grid = new TreeDataGrid();
        using var activator = new ViewModelActivator();
        var model = Substitute.For<ILoadoutGroupFilesViewModel>();
        model.Activator.Returns(activator);
        var page = new FilePage { ViewModel = model, Content = grid };
        TreeDataGridViewHelper.SetupTreeDataGridAdapter<FilePage, ILoadoutGroupFilesViewModel,
            CompositeItemModel<GamePath>, GamePath>(page, grid, static vm => vm.FileTreeAdapter!);
        Show(page, () =>
        {
            Assert.Same(model, page.ViewModel);
            Assert.Null(model.FileTreeAdapter);
            if (removeModel) page.ViewModel = null;
            grid.RaiseEvent(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.A,
                KeyModifiers = KeyModifiers.Control,
            });
            Assert.Null(grid.Source);
            if (removeModel) Assert.Null(page.ViewModel);
            else Assert.Same(model, page.ViewModel);
        });
    });

    private static void Show(UserControl page, Action check)
    {
        var window = new Window { Width = 900, Height = 600, Content = page };
        try
        {
            window.Show();
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            Assert.True(page.IsLoaded);
            check();
        }
        finally
        {
            window.Close();
        }
        Assert.False(page.IsLoaded);
    }

    private async Task OnUi(Action check)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(check);
    }
}
