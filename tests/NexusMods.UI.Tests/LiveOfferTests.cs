using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class LiveOfferTests(AvaloniaApp app)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewReleasesAndPinsChangeOnlyTheRelevantAction(bool installed)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var conn = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var game = NmaFixture.Game(services);
        var profile = await manager.CreateLoadout(game, "Разные действия");
        var catalog = VersionCatalog.For(services);
        Task<ModRelease[]> Add(string version) => catalog.AddArchivesAsync(
            [VersionCatalogTests.Archive(fixture.Root, "Мост", version, "bridge")], default);
        var item = Assert.Single(await Add("1.0"));
        if (installed) await manager.InstallItem(LibraryItem.Load(conn.Db, item.Id), profile.LoadoutId);

        await WindowHost.OnUi(async () =>
        {
            using var table = new Table(services, new LibraryFilter(profile.LoadoutId, game.Game));
            using var activation = table.Activate();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            async Task Until(Func<bool> predicate)
            {
                while (!predicate()) await Task.Delay(20, deadline.Token);
            }

            await Until(() => table.Row(item.Id.Value) != null);
            var row = table.Row(item.Id.Value)!;
            VersionHint? Current() => row.TryGet<VersionHintComponent>(VersionHintComponent.Key, out var component)
                ? component.Value.Value : null;
            Assert.Null(Current());

            await Add("1.1");
            await Until(() => Current()?.Target == "1.1");
            Assert.Equal(installed, Current()!.Update);
            Assert.Equal("1.0", Current()!.Current);
            await Add("1.2");
            await Until(() => Current()?.Target == "1.2");
            Assert.Equal(installed, Current()!.Update);
            Assert.Same(row, table.Row(item.Id.Value));
            await catalog.PinAsync(item, true);
            await Until(() => Current() == null);
            Assert.Same(row, table.Row(item.Id.Value));
            await catalog.PinAsync(item with { Pinned = true }, false);
            await Until(() => Current()?.Target == "1.2");
            Assert.Equal(installed, Current()!.Update);
            Assert.Same(row, table.Row(item.Id.Value));
            Assert.Equal("1.0", row.Get<VersionComponent>(LibraryColumns.ItemVersion.CurrentVersionComponentKey).Value.Value);
        });
    }

    private sealed class Table(IServiceProvider services, LibraryFilter filter) : LibraryTreeDataGridAdapter(services, filter)
    {
        public CompositeItemModel<EntityId>? Row(EntityId key) => Roots.FirstOrDefault(row => row.Key == key);
    }
}
