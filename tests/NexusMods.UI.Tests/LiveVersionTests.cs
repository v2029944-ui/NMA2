using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.App.UI.Workbench;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Library;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class LiveVersionTests(AvaloniaApp app)
{
    [Fact]
    public async Task ARowAlreadyInTheMetadataCacheShowsTheNewVersionAfterRename()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var installation = NmaFixture.Game(services);
        var profile = await manager.CreateLoadout(installation, "Открытая библиотека");
        var file = VersionCatalogTests.Archive(fixture.Root, "Река", "1.0", "bridge");
        var catalog = VersionCatalog.For(services);
        var archive = Assert.Single(await catalog.AddArchivesAsync([file], default));
        var initial = await catalog.ReadDetailsAsync(LibraryFile.Load(connection.Db, archive.Id), default);
        Assert.Equal("1.0", initial.Version);
        await WindowHost.OnUi(async () =>
        {
            using var table = new Table(services, new LibraryFilter(profile.LoadoutId, installation.Game));
            using var activation = table.Activate();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            while (table.Version(archive.Id.Value) == null) await Task.Delay(20, timeout.Token);
            Assert.Equal("1.0", table.Version(archive.Id.Value));

            using var tx = connection.BeginTransaction();
            tx.Add(archive.Id.Value, LibraryFile.FileName, (RelativePath)"Река v1.1.zip");
            await tx.Commit();
            while (!timeout.IsCancellationRequested && table.Version(archive.Id.Value) != "1.1") await Task.Delay(20);
            Assert.Equal("1.1", table.Version(archive.Id.Value));
        });
    }

    private sealed class Table(IServiceProvider services, LibraryFilter filter) : LibraryTreeDataGridAdapter(services, filter)
    {
        public string? Version(EntityId id) => Roots.FirstOrDefault(row => row.Key == id)
            ?.Get<VersionComponent>(LibraryColumns.ItemVersion.CurrentVersionComponentKey).Value.Value;
    }
}
