using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.UI.Tests;

public sealed partial class GameIndexTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConflictingBytesAfterRepairAreKeptAsAnIndependentOverride(bool changedOnDisk)
    {
        await using var services = Open();
        var game = NmaFixture.Game(services);
        const string relative = "archive/pc/mod/edited.archive";
        var patch = ManifestFile(relative, "game patch");
        var target = game.Locations.ToAbsolutePath(patch.Path);
        target.Parent.CreateDirectory();
        await target.WriteAllBytesAsync("old"u8.ToArray());
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Test");
        await manager.DeactivateCurrentLoadout(game);
        var hashes = Assert.IsType<IndexHashes>(services.GetRequiredService<IFileHashesService>());
        hashes.Files = [patch];
        await target.WriteAllBytesAsync("game patch"u8.ToArray());
        var sync = Synchronizer(game);
        var repaired = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
        Assert.Equal(GameIndexStatus.Ready, repaired.Status);
        await sync.ConfirmGameIndexAsync(repaired, default);

        var folder = Directory.CreateTempSubdirectory("nma2-stale-");
        try
        {
            var archive = VersionCatalogTests.Archive(folder, "Demo", "1.0", "edited");
            var path = services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(archive);
            var mod = await services.GetRequiredService<ILibraryService>().AddLocalFile(path);
            var db = services.GetRequiredService<IConnection>();
            var result = await manager.InstallItem(LibraryItem.Load(db.Db, mod.Id), profile.LoadoutId);
            Assert.NotNull(result.LoadoutItemGroup);
            if (changedOnDisk)
            {
                hashes.Files = [];
                await target.WriteAllBytesAsync("external edit"u8.ToArray());
            }
            else hashes.Files = [ManifestFile(relative, "next patch")];

            await sync.Synchronize(profile.Rebase());
            var expected = changedOnDisk ? "external edit" : "game patch";
            Assert.Equal(expected, await target.ReadAllTextAsync());
            var overrides = LoadoutOverridesGroup.FindByOverridesFor(db.Db, profile.Id)
                .SelectMany(group => group.AsLoadoutItemGroup().Children.OfTypeLoadoutItemWithTargetPath());
            var item = Assert.Single(overrides, item => (GamePath)item.TargetPath == patch.Path);
            Assert.True(item.TryGetAsLoadoutFile(out var saved));
            Assert.Equal(ManifestFile(relative, expected).Hash, saved.Hash);
        }
        finally { folder.Delete(recursive: true); }
    }
}
