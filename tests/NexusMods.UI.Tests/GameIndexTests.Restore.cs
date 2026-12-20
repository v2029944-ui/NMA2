using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

public sealed partial class GameIndexTests
{
    [Fact]
    public async Task RemovingAModRestoresTheRepairedBuildEvenAfterTheManifestDisappears()
    {
        await using var services = Open();
        var game = NmaFixture.Game(services);
        var patch = ManifestFile("archive/pc/mod/restore.archive", "store patch");
        var target = game.Locations.ToAbsolutePath(patch.Path);
        target.Parent.CreateDirectory();
        await target.WriteAllBytesAsync("store original"u8.ToArray());
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Test");
        await manager.DeactivateCurrentLoadout(game);

        var hashes = Assert.IsType<IndexHashes>(services.GetRequiredService<IFileHashesService>());
        hashes.Version = "2.0";
        hashes.Files = [patch];
        await target.WriteAllBytesAsync("store patch"u8.ToArray());
        var sync = Synchronizer(game);
        var repaired = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
        Assert.Equal(GameIndexStatus.Ready, repaired.Status);
        await sync.ConfirmGameIndexAsync(repaired, default);
        hashes.Files = [];

        var folder = Directory.CreateTempSubdirectory("nma2-repair-");
        try
        {
            var archive = VersionCatalogTests.Archive(folder, "Demo", "1.0", "restore");
            var path = services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(archive);
            var mod = await services.GetRequiredService<ILibraryService>().AddLocalFile(path);
            var db = services.GetRequiredService<IConnection>();
            var result = await manager.InstallItem(LibraryItem.Load(db.Db, mod.Id), profile.LoadoutId);
            Assert.NotNull(result.LoadoutItemGroup);
            await sync.Synchronize(profile.Rebase());
            Assert.Equal("Demo-1.0", await target.ReadAllTextAsync());
            await manager.DeactivateCurrentLoadout(game);
            Assert.Equal("store patch", await target.ReadAllTextAsync());
            var final = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
            Assert.Equal(GameIndexOrigin.Local, Assert.Single(final.Files).Origin);
        }
        finally { folder.Delete(recursive: true); }
    }
}
