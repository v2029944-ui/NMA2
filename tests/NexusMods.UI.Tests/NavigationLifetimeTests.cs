using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.LeftMenu.Downloads;
using NexusMods.App.UI.LeftMenu.Home;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.Downloads;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.UI.Tests.Framework;
using R3;
using Row = NexusMods.App.UI.Controls.CompositeItemModel<NexusMods.MnemonicDB.Abstractions.EntityId>;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class NavigationLifetimeTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task ThePreviousWorkspaceMenuIsGoneOnTheFirstFrame()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            var controller = window.ViewModel!.WorkspaceController;
            var games = new PageData { FactoryId = MyGamesPageFactory.StaticId, Context = new MyGamesPageContext() };
            var downloads = new PageData { FactoryId = DownloadsPageFactory.StaticId, Context = new DownloadsPageContext() };
            void Home() => controller.ChangeOrCreateWorkspaceByContext<HomeContext>(() => games);
            void Downloads() => controller.ChangeOrCreateWorkspaceByContext<DownloadsContext>(() => downloads);
            void FirstFrame<T>() where T : Control
            {
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                var menus = window.GetVisualDescendants().OfType<Control>()
                    .Where(view => view is HomeLeftMenuView or DownloadsLeftMenuView)
                    .Where(view => view.IsEffectivelyVisible);
                Assert.IsType<T>(Assert.Single(menus));
            }

            Home();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            FirstFrame<HomeLeftMenuView>();
            Downloads();
            FirstFrame<DownloadsLeftMenuView>();
            Home();
            FirstFrame<HomeLeftMenuView>();
            Downloads();
            Home();
            Downloads();
            FirstFrame<DownloadsLeftMenuView>();
            Home();
            FirstFrame<HomeLeftMenuView>();
        });
    }

    [Fact]
    public async Task QueuedChangesCannotPopulateAReactivatedTable()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            using var source = new SourceCache<Row, EntityId>(row => row.Key);
            using var table = new DeferredTable(services, source);
            using var abandoned = new Row(EntityId.From(1));
            using (table.Activate())
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                source.AddOrUpdate(abandoned);
                Assert.False(table.HasSnapshot.Value);
            }

            source.Clear();
            using var next = table.Activate();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.False(table.HasSnapshot.Value);
            Assert.False(table.ShowEmptyState.Value);
            Assert.Empty(table.SelectedModels);
            Assert.Equal(0, table.SourceCount.Value);
            Assert.False(abandoned.IsActivated);
            source.AddOrUpdate(new Row(EntityId.From(2)));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(table.HasSnapshot.Value);
            Assert.Equal(1, table.SourceCount.Value);
        });
    }

    [Fact]
    public async Task ColdConcurrentAndLateReadersPublishRowsBeforeReadiness()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var isolated = fixture.Open();
        var game = NmaFixture.Game(isolated);
        var manager = isolated.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Snapshot");
        var archive = VersionCatalogTests.Archive(fixture.Root, "Rain", "1.0", "rain");
        Assert.Single(await VersionCatalog.For(isolated).AddArchivesAsync([archive], default));
        var filter = new LibraryFilter(profile.LoadoutId, game.Game);
        await WindowHost.OnUi(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var first = new LibraryTreeDataGridAdapter(isolated, filter);
            using var active = first.Activate();
            for (var i = 0; i < 3; i++)
            {
                using var reader = new LibraryTreeDataGridAdapter(isolated, filter);
                var counts = new List<int>();
                using var watch = reader.HasSnapshot.Subscribe(ready =>
                {
                    if (ready) counts.Add(reader.SourceCount.Value);
                });
                using var subscription = reader.Activate();
                while (!reader.HasSnapshot.Value || !first.HasSnapshot.Value) await Task.Delay(10, timeout.Token);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(new[] { 1 }, counts);
                Assert.False(reader.ShowEmptyState.Value);
                Assert.Equal(1, first.SourceCount.Value);
            }
        });
    }

    private sealed class DeferredTable(IServiceProvider provider, SourceCache<Row, EntityId> source)
        : LibraryTreeDataGridAdapter(provider, new LibraryFilter(default, NmaFixture.Game(provider).Game))
    {
        protected override IObservable<IChangeSet<Row, EntityId>> GetRootsObservable(bool viewHierarchical) =>
            source.Connect();
    }
}
