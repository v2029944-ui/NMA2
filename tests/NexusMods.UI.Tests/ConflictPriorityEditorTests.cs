using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.App.UI.Pages.Sorting;
using NexusMods.HyperDuck;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ConflictPriorityEditorTests(AvaloniaApp app)
{
    private static async Task<(LoadoutId Profile, LoadoutItemGroupPriority.ReadOnly[] Priorities)> Setup(
        IServiceProvider services, NmaFixture fixture)
    {
        var manager = services.GetRequiredService<ILoadoutManager>();
        var library = services.GetRequiredService<ILibraryService>();
        var db = services.GetRequiredService<IConnection>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Порядок");
        var priorities = new List<LoadoutItemGroupPriority.ReadOnly>();
        foreach (var title in new[] { "Dawn", "Noon", "Dusk" })
        {
            var archive = VersionCatalogTests.Archive(fixture.Root, title, "1.0");
            var file = await library.AddLocalFile(services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(archive));
            var installed = await manager.InstallItem(LibraryItem.Load(db.Db, file.Id), profile.LoadoutId);
            var group = installed.LoadoutItemGroup!.Value;
            priorities.Add(Assert.Single(LoadoutItemGroupPriority.FindByTarget(db.Db, group.Id)));
        }
        return (profile.LoadoutId, priorities.OrderBy(row => row.Priority).ToArray());
    }

    [Fact]
    public async Task DescribesTheActualWinnerAndRestoresTheCompletePreviousOrder()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var (profile, rows) = await Setup(services, fixture);
        var connection = services.GetRequiredService<IConnection>();
        var editor = new ConflictPriorityEditor(connection, services.GetRequiredService<ILoadoutManager>(), profile);
        var before = LoadoutItemGroupPriority.FindByLoadout(connection.Db, profile)
            .ToDictionary(row => row.Id, row => row.Priority);
        var first = rows[0];
        var last = rows[2];

        void VerifyWinner(EntityId expected)
        {
            var conflicts = FileConflictsTreeDataGridAdapter.GetPriorityConflicts(connection, first.Id).ToArray();
            Assert.Equal(2, conflicts.Length);
            Assert.All(conflicts, pair => Assert.Equal(expected, pair.WinnerPriorityId));
            Assert.Equal(2, conflicts.Select(pair => pair.LoserPriorityId).Distinct().Count());
            var details = FileConflictsViewModel.DescribeConflicts(connection.Db,
                new FileConflictsTreeDataGridAdapter.ViewConflictsMessage(first.LoadoutItemGroupPriorityId, conflicts));
            Assert.Contains(UiText.HigherWins, details);
            Assert.Contains("lights.archive", details, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(UiText.ReviewUiPriorityTie, details);
            foreach (var row in rows)
                Assert.Contains(LoadoutItemGroupPriority.Load(connection.Db, row.Id).Target.AsLoadoutItem().Name, details);
        }

        VerifyWinner(last.Id);
        Assert.False(editor.CanUndo);
        Assert.True(await editor.MoveAsync([first.LoadoutItemGroupPriorityId], last.LoadoutItemGroupPriorityId));
        Assert.True(editor.CanUndo);
        VerifyWinner(first.Id);
        Assert.True(await editor.UndoAsync());
        Assert.False(editor.CanUndo);
        Assert.False(await editor.UndoAsync());
        VerifyWinner(last.Id);
        Assert.Equal(before.Count, LoadoutItemGroupPriority.FindByLoadout(connection.Db, profile).Count());
        foreach (var entry in before)
            Assert.Equal(entry.Value, LoadoutItemGroupPriority.Load(connection.Db, entry.Key).Priority);
    }

    [Fact]
    public async Task AnotherEditInvalidatesUndoWithoutRewritingThatEdit()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var (profile, rows) = await Setup(services, fixture);
        var connection = services.GetRequiredService<IConnection>();
        var editor = new ConflictPriorityEditor(connection, services.GetRequiredService<ILoadoutManager>(), profile);
        Assert.False(await editor.MoveAsync([], null));
        Assert.False(await editor.MoveAsync([rows[0].LoadoutItemGroupPriorityId], rows[0].LoadoutItemGroupPriorityId));
        Assert.True(await editor.MoveAsync([rows[2].LoadoutItemGroupPriorityId], null));
        var manual = ConflictPriority.From(934);
        using var tx = connection.BeginTransaction();
        tx.Add(rows[1].Id, LoadoutItemGroupPriority.Priority, manual);
        await tx.Commit();
        Assert.False(await editor.UndoAsync());
        Assert.False(editor.CanUndo);
        Assert.Equal(manual, LoadoutItemGroupPriority.Load(connection.Db, rows[1].Id).Priority);
        Assert.True(LoadoutItemGroupPriority.Load(connection.Db, rows[2].Id).Priority.Value <
            LoadoutItemGroupPriority.Load(connection.Db, rows[0].Id).Priority.Value);
    }

    [Fact]
    public async Task KeyboardMoveAndUndoUseTheSameOrderAsDragAndDrop()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var (profile, rows) = await Setup(services, fixture);
        var connection = services.GetRequiredService<IConnection>();
        await WindowHost.OnUi(async () =>
        {
            var model = ActivatorUtilities.CreateInstance<FileConflictsViewModel>(services, profile);
            var view = new FileConflictsView { ViewModel = model, DataContext = model };
            var window = new Window { Width = 1050, Height = 720, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                Assert.True(view.IsLoaded);
                var grid = Assert.IsType<TreeDataGrid>(view.FindControl<TreeDataGrid>("FileConflictsTreeDataGrid"));
                var undo = Assert.IsType<Button>(view.FindControl<Button>("UndoPriority"));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                while (grid.Source?.Rows.Count is not >= 3) await Task.Delay(25, timeout.Token);
                window.UpdateLayout();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var adapter = model.TreeDataGridAdapter;
                adapter.SelectAll();
                var first = Assert.Single(adapter.SelectedModels, item => item.Key == rows[0].Id);
                adapter.ClearSelection();
                adapter.SelectedModels.Add(first);
                Assert.False(undo.IsEnabled);
                var move = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down, KeyModifiers = KeyModifiers.Alt };
                grid.RaiseEvent(move);
                Assert.True(move.Handled);
                while (!undo.IsEnabled) await Task.Delay(25, timeout.Token);
                Assert.True(LoadoutItemGroupPriority.Load(connection.Db, rows[0].Id).Priority.Value >
                    LoadoutItemGroupPriority.Load(connection.Db, rows[1].Id).Priority.Value);
                var revert = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Z, KeyModifiers = KeyModifiers.Control };
                grid.RaiseEvent(revert);
                Assert.True(revert.Handled);
                while (model.PriorityStatus.Value != UiText.ReviewUiPriorityRestored) await Task.Delay(25, timeout.Token);
                Assert.False(undo.IsEnabled);
                foreach (var row in rows)
                    Assert.Equal(row.Priority, LoadoutItemGroupPriority.Load(connection.Db, row.Id).Priority);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
