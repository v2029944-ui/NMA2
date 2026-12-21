using Avalonia.Threading;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.UI.Tests.Framework;
using R3;
using Row = NexusMods.App.UI.Controls.CompositeItemModel<NexusMods.MnemonicDB.Abstractions.EntityId>;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GridSnapshotTests(AvaloniaApp app, IServiceProvider services)
{
    private static async Task FlushAsync() =>
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    [Fact]
    public async Task SwitchingSourcesClearsSelectionAndIgnoresThePreviousStream()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            using var first = new SourceCache<Row, EntityId>(row => row.Key);
            using var second = new SourceCache<Row, EntityId>(row => row.Key);
            using var table = new SwitchingTable(services, first, second);
            using var activation = table.Activate();
            await FlushAsync();
            Assert.False(table.HasSnapshot.Value);
            Assert.False(table.ShowEmptyState.Value);
            Assert.True(table.IsSourceEmpty.Value);

            first.AddOrUpdate(new Row(EntityId.From(1)));
            await FlushAsync();
            Assert.True(table.HasSnapshot.Value);
            Assert.False(table.ShowEmptyState.Value);
            Assert.False(table.IsSourceEmpty.Value);
            table.SelectAll();
            Assert.Single(table.SelectedModels);

            table.ViewHierarchical.Value = false;
            await FlushAsync();
            Assert.Empty(table.SelectedModels);
            Assert.False(table.HasSnapshot.Value);
            Assert.False(table.ShowEmptyState.Value);
            Assert.True(table.IsSourceEmpty.Value);
            using var late = new Row(EntityId.From(2));
            first.AddOrUpdate(late);
            await FlushAsync();
            Assert.Equal(0, table.SourceCount.Value);
            Assert.False(table.HasSnapshot.Value);

            var current = new Row(EntityId.From(3));
            second.AddOrUpdate(current);
            await FlushAsync();
            Assert.Same(current, Assert.Single(table.VisibleRows));
            Assert.False(table.ShowEmptyState.Value);
            second.Remove(current);
            await FlushAsync();
            Assert.True(table.HasSnapshot.Value);
            Assert.True(table.ShowEmptyState.Value);
            Assert.True(table.IsSourceEmpty.Value);
        });
    }

    [Fact]
    public async Task EmptyArchiveSnapshotAndLateReadersResolveEvenWithoutAnyRows()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var isolated = fixture.Open();
        var installation = NmaFixture.Game(isolated);
        var manager = isolated.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(installation, "Empty");
        var filter = new LibraryFilter(profile.LoadoutId, installation.Game);
        await WindowHost.OnUi(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var first = new LibraryTreeDataGridAdapter(isolated, filter);
            using var active = first.Activate();
            while (!first.HasSnapshot.Value) await Task.Delay(10, timeout.Token);
            Assert.True(first.ShowEmptyState.Value);
            using var late = new LibraryTreeDataGridAdapter(isolated, filter);
            using var reader = late.Activate();
            while (!late.HasSnapshot.Value) await Task.Delay(10, timeout.Token);
            Assert.True(late.ShowEmptyState.Value);
            Assert.Equal(0, late.SourceCount.Value);
        });
    }

    [Fact]
    public async Task FirstSnapshotNeverAnnouncesEmptyForInstalledRowsAndRespectsOtherProfiles()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var isolated = fixture.Open();
        var game = NmaFixture.Game(isolated);
        var manager = isolated.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Installed");
        var other = await manager.CreateLoadout(game, "Other");
        var archive = VersionCatalogTests.Archive(fixture.Root, "River", "1.0", "river");
        var item = Assert.Single(await VersionCatalog.For(isolated).AddArchivesAsync([archive], default));
        await manager.InstallItem(LibraryItem.Load(isolated.GetRequiredService<IConnection>().Db, item.Id), profile.LoadoutId);

        await WindowHost.OnUi(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var library = new LibraryTreeDataGridAdapter(isolated, new LibraryFilter(profile.LoadoutId, game.Game));
            using var mods = new LoadoutTreeDataGridAdapter(isolated, new LoadoutFilter
            {
                LoadoutId = profile.LoadoutId,
                CollectionGroupId = default,
            });
            using var filtered = new LoadoutTreeDataGridAdapter(isolated, new LoadoutFilter
            {
                LoadoutId = other.LoadoutId,
                CollectionGroupId = default,
            });
            var empty = new List<bool>();
            using var observeLibrary = library.ShowEmptyState.Subscribe(empty.Add);
            using var observeMods = mods.ShowEmptyState.Subscribe(empty.Add);
            using var active = library.Activate();
            using var visible = mods.Activate();
            using var hidden = filtered.Activate();
            while (!filtered.HasSnapshot.Value || mods.SourceCount.Value != 1 || library.SourceCount.Value != 1)
                await Task.Delay(10, timeout.Token);
            await FlushAsync();
            Assert.True(library.HasSnapshot.Value);
            Assert.True(mods.HasSnapshot.Value);
            Assert.DoesNotContain(true, empty);
            Assert.True(filtered.ShowEmptyState.Value);
            Assert.Equal(0, filtered.SourceCount.Value);
        });
    }

    private sealed class SwitchingTable(IServiceProvider provider, SourceCache<Row, EntityId> first, SourceCache<Row, EntityId> second)
        : LibraryTreeDataGridAdapter(provider, new LibraryFilter(default, NmaFixture.Game(provider).Game))
    {
        public Row[] VisibleRows => Roots.ToArray();

        protected override IObservable<IChangeSet<Row, EntityId>> GetRootsObservable(bool viewHierarchical) =>
            (viewHierarchical ? first : second).Connect();
    }
}
