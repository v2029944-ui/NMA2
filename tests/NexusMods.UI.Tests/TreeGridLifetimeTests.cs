using Avalonia.Controls;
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
public sealed class TreeGridLifetimeTests(AvaloniaApp app)
{
    private sealed class FileGridHost : ReactiveUserControl<ILoadoutGroupFilesViewModel> { }

    [Fact]
    public Task ClosingConflictsWithoutDataDoesNotSaveAnAbsentSortingState() => OnUi(() =>
    {
        var view = new FileConflictsView();
        Assert.Null(view.ViewModel);
        var window = new Window { Content = view, Width = 860, Height = 600 };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.True(window.IsVisible);
            Assert.NotNull(view.FindControl<TreeDataGrid>("FileConflictsTreeDataGrid"));
        }
        finally
        {
            window.Close();
        }
        Assert.False(window.IsVisible);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task GridMayReceiveInputOrDetachBeforeTheFileListIsReady(bool clearModel)
        => OnUi(() =>
        {
            var grid = new TreeDataGrid();
            using var activator = new ViewModelActivator();
            var model = Substitute.For<ILoadoutGroupFilesViewModel>();
            model.Activator.Returns(activator);
            Assert.Null(model.FileTreeAdapter);
            var view = new FileGridHost { Content = grid, ViewModel = model };
            TreeDataGridViewHelper.SetupTreeDataGridAdapter<FileGridHost,
                ILoadoutGroupFilesViewModel, CompositeItemModel<GamePath>, GamePath>(
                view, grid, vm => vm.FileTreeAdapter!, enableDragAndDrop: true);
            var window = new Window { Content = view, Width = 400, Height = 160 };
            try
            {
                window.Show();
                window.UpdateLayout();
                Assert.Same(model, view.ViewModel);
                if (clearModel) view.ViewModel = null;
                grid.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent,
                    Key = Key.A,
                    KeyModifiers = KeyModifiers.Control,
                });
                Assert.Null(grid.Source);
                Assert.Null(model.FileTreeAdapter);
                if (clearModel) Assert.Null(view.ViewModel);
                else Assert.Same(model, view.ViewModel);
            }
            finally
            {
                window.Close();
            }
            Assert.False(window.IsVisible);
        });

    private async Task OnUi(Action check)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(check);
    }
}
