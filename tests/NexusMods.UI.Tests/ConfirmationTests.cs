using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Workbench;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ConfirmationTests
{
    [Fact]
    public async Task ANewTargetBetweenReviewAndConfirmationInvalidatesTheWholeOperation()
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var directory = Directory.CreateTempSubdirectory("NMA2-change-");
        try
        {
            var catalog = new VersionCatalog(services);
            var db = services.GetRequiredService<IConnection>();
            var manager = services.GetRequiredService<ILoadoutManager>();
            var game = services.GetRequiredService<IGameRegistry>().LocateGameInstallations()
                .Single(x => x.LocatorResult.Locator is UniversalStubbedGameLocator<Cyberpunk2077Game>);
            var id = (await manager.CreateLoadout(game, "Confirmation")).LoadoutId;
            string Archive(string version) => VersionCatalogTests.Archive(directory, "Street garden", version, "streetgarden");
            var items = await catalog.AddArchivesAsync([Archive("1.0"), Archive("1.1")], default);
            await manager.InstallItem(LibraryItem.Load(db.Db, items[0].Id), id);
            var old = (await catalog.ReadAsync(id, default)).Single(row => row.File.Id == items[0].Id);
            Assert.Equal(items[1].Id, old.Next!.Id);
            var latest = (await catalog.AddArchivesAsync([Archive("1.2")], default)).Single();
            var options = new BatchOptions(id, false, true, catalog.Relations());
            var prepared = false;
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
                catalog.UpdateBatchAsync([old], true, false, default, preparing: () => prepared = true, options: options));
            Assert.False(prepared);
            Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, items[0].Id));
            Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, items[1].Id));
            Assert.DoesNotContain(catalog.Pending(), batch => batch.Profile == id.Value.Value);
            var current = (await catalog.ReadAsync(id, default)).Single(row => row.File.Id == items[0].Id);
            Assert.Equal(latest.Id, current.Next!.Id);
            await catalog.UpdateBatchAsync([current], false, false, default, options: options);
            Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, latest.Id));
        }
        finally { directory.Delete(recursive: true); }
    }
}
