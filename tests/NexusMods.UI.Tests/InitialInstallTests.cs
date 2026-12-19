using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class InitialInstallTests(AvaloniaApp app)
{
    [Fact]
    public async Task TheFirstPublishedRowAlreadyContainsItsInstalledState()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var game = NmaFixture.Game(services);
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Состояние при открытии");
        var archive = VersionCatalogTests.Archive(fixture.Root, "Мост", "1.0", "bridge");
        var file = Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([archive], default));
        await manager.InstallItem(LibraryItem.Load(connection.Db, file.Id), profile.LoadoutId);
        var filter = new LibraryFilter(profile.LoadoutId, game.Game);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        for (var i = 0; i < 64; i++)
        {
            var provider = new LocalFileDataProvider(services);
            var changes = await provider.ObserveLibraryItems(filter).FirstAsync().ToTask(timeout.Token);
            using var row = Assert.Single(changes).Current;
            Assert.Equal(file.Id.Value, row.Key);
            Assert.True(row.TryGet<DateComponent>(SharedColumns.InstalledDate.ComponentKey, out _));
        }
    }
}
