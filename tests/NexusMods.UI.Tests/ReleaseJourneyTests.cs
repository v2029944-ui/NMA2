using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ReleaseJourneyTests
{
    [Fact]
    public async Task ScanInstallUpdateRollBackAndRemoveInATemporaryGame()
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        using var catalog = new VersionCatalog(services);
        var database = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var library = services.GetRequiredService<ILibraryService>();
        var game = NmaFixture.Game(services);
        var fs = game.LocatorResult.Path.FileSystem;
        Assert.True(fs.GetKnownPath(KnownPath.MyDocumentsDirectory).InFolder(fs.GetKnownPath(KnownPath.HomeDirectory)));
        var directory = game.Locations[LocationId.Game].Path;
        var original = directory.Combine("archive/pc/content/basegame.archive");
        original.Parent.CreateDirectory();
        await original.WriteAllTextAsync("base");
        var mod = directory.Combine("archive/pc/mod/night.archive");
        var unused = directory.Combine("archive/pc/mod/metro.archive");
        var paths = new[]
        {
            VersionCatalogTests.Archive(fixture.Root, "Ночь", "1.0", "night"),
            VersionCatalogTests.Archive(fixture.Root, "Ночь", "2.0", "night"),
            VersionCatalogTests.Archive(fixture.Root, "Метро", "1.0", "metro"),
        };
        string[] Fingerprints() => paths.Select(p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))).ToArray();
        var before = Fingerprints();
        var scan = await ArchiveReview.ScanAsync(paths, default);
        Assert.True(scan.CanImport);
        Assert.Equal(3, scan.Packages.Count);
        Assert.All(scan.Packages, p => Assert.Equal(1, p.Files));
        Assert.Equal(1, scan.Totals.Conflicts);
        Assert.False(mod.FileExists);
        Assert.False(unused.FileExists);

        var profile = await manager.CreateLoadout(game, "Релиз");
        var versions = await catalog.AddArchivesAsync(paths, default, reviewed: scan, profile: profile.LoadoutId);
        Assert.Equal(3, versions.Length);
        await manager.InstallItem(LibraryItem.Load(database.Db, versions[0].Id), profile.LoadoutId);
        await CheckDeployed("Ночь-1.0");
        var rows = await catalog.ReadAsync(profile.LoadoutId, default);
        var plan = VersionCatalog.Plan(rows.Where(r => r.File.Id == versions[0].Id), rows);
        Assert.Single(plan);
        var options = new BatchOptions(profile.LoadoutId, true, true, catalog.Relations());
        var result = await catalog.UpdateBatchAsync(plan, true, false, default, options: options);
        Assert.Equal(1, result.Reserved);
        await CheckDeployed("Ночь-2.0");

        var receipt = Assert.Single(catalog.History());
        Assert.True(catalog.CanUndo(receipt));
        await catalog.UndoAsync(receipt.Id, default);
        await CheckDeployed("Ночь-1.0");

        await manager.DeleteLoadout(profile.LoadoutId);
        Assert.False(Loadout.Load(database.Db, profile.LoadoutId).IsValid());
        await library.RemoveLibraryItems(versions.Select(v => LibraryItem.Load(database.Db, v.Id)), GarbageCollectorRunMode.RunSynchronously);
        Assert.All(versions, v => Assert.False(LibraryItem.Load(database.Db, v.Id).IsValid()));
        Assert.False(mod.FileExists);
        Assert.False(unused.FileExists);
        Assert.Equal("base", await original.ReadAllTextAsync());
        Assert.Equal(before, Fingerprints());

        async Task CheckDeployed(string expected)
        {
            await game.GetGame().Synchronizer.Synchronize(profile.Rebase());
            Assert.Equal(expected, await mod.ReadAllTextAsync());
            Assert.False(unused.FileExists);
            Assert.Equal("base", await original.ReadAllTextAsync());
        }
    }
}
