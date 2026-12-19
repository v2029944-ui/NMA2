using System.IO.Compression;
using System.Reactive.Linq;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Pages;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using Fallout = NexusMods.Games.CreationEngine.Fallout4.Fallout4;
using Skyrim = NexusMods.Games.CreationEngine.SkyrimSE.SkyrimSE;

namespace NexusMods.UI.Tests;

public sealed partial class GameSupportTests
{
    private static string CommonAsset(DirectoryInfo folder, int version)
    {
        var path = Path.Combine(folder.FullName, $"Northern Skies v{version}.0.zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var entry = archive.CreateEntry("Data/Textures/Sky/clouds.dds").Open();
        entry.WriteByte((byte)version);
        return path;
    }

    [Fact]
    public async Task LocalVersionsAndCleanupStayWithTheirGameEvenWhenPathsMatch()
    {
        await using var service = Open();
        var skyrim = Find<Skyrim>(service);
        var fallout = Find<Fallout>(service);
        await Seed(skyrim, "SkyrimSE.exe");
        await Seed(fallout, "Fallout4.exe");
        var manager = service.GetRequiredService<ILoadoutManager>();
        var a = await manager.CreateLoadout(skyrim, "Север");
        var b = await manager.CreateLoadout(fallout, "Бостон");
        var catalog = new VersionCatalog(service);
        var folder = Directory.CreateTempSubdirectory("NMA2 libraries ");
        try
        {
            var first = CommonAsset(folder, 1);
            var files = await catalog.AddArchivesAsync([first, CommonAsset(folder, 2)], default, profile: a.LoadoutId);
            var other = (await catalog.AddArchivesAsync([CommonAsset(folder, 3)], default, profile: b.LoadoutId)).Single();
            var again = (await catalog.AddArchivesAsync([first], default, profile: a.LoadoutId)).Single();
            again.Id.Should().Be(files[0].Id);
            var all = await catalog.ReadAsync(null, default);
            all.Should().HaveCount(3);
            all.Single(c => c.File.Id == files[0].Id).Next!.Id.Should().Be(files[1].Id);
            all.Single(c => c.File.Id == files[1].Id).Next.Should().BeNull();
            (await catalog.ReadAsync(b.LoadoutId, default)).Single().File.Id.Should().Be(other.Id);
            (await catalog.ReadAsync(a.LoadoutId, default)).Should().HaveCount(2);
            (await catalog.RemoveOldAsync([new ModChoice(files[1], other, null)], default)).Should().Be(0);

            var db = service.GetRequiredService<IConnection>().Db;
            Func<Task> wrongGame = async () => await manager.InstallItem(LibraryItem.Load(db, files[1].Id), b.LoadoutId);
            await wrongGame.Should().ThrowAsync<InvalidOperationException>();
            var separate = (await catalog.AddArchivesAsync([first], default, profile: b.LoadoutId)).Single();
            separate.Id.Should().NotBe(files[0].Id);
            var choice = (await catalog.ReadAsync(b.LoadoutId, default)).Single(c => c.File.Id == separate.Id);
            choice.Next!.Id.Should().Be(other.Id);
            (await catalog.RemoveOldAsync([choice], default)).Should().Be(1);
            (await catalog.ReadAsync(a.LoadoutId, default)).Should().HaveCount(2);
            File.Exists(first).Should().BeTrue();
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task LibraryCounterShowsAssignedAndSharedArchivesOnly()
    {
        await using var service = Open();
        var skyrim = Find<Skyrim>(service);
        var fallout = Find<Fallout>(service);
        await Seed(skyrim, "SkyrimSE.exe");
        await Seed(fallout, "Fallout4.exe");
        var manager = service.GetRequiredService<ILoadoutManager>();
        var a = await manager.CreateLoadout(skyrim, "Первый");
        var b = await manager.CreateLoadout(fallout, "Второй");
        var catalog = new VersionCatalog(service);
        var folder = Directory.CreateTempSubdirectory("NMA2 shared ");
        try
        {
            var shared = (await catalog.AddArchivesAsync([CommonAsset(folder, 1)], default)).Single();
            shared.TargetGame.Should().BeNull();
            await catalog.AddArchivesAsync([CommonAsset(folder, 2)], default, profile: a.LoadoutId);
            var provider = new LocalFileDataProvider(service);
            var first = new LibraryFilter(a.LoadoutId, skyrim.Game);
            var second = new LibraryFilter(b.LoadoutId, fallout.Game);
            (await provider.CountLibraryItems(first).FirstAsync(n => n != 0).Timeout(TimeSpan.FromSeconds(5))).Should().Be(2);
            (await provider.CountLibraryItems(second).FirstAsync(n => n != 0).Timeout(TimeSpan.FromSeconds(5))).Should().Be(1);
            var visible = await catalog.ReadAsync(b.LoadoutId, default);
            visible.Single().File.Id.Should().Be(shared.Id);
            visible.Single().Next.Should().BeNull();
            (await catalog.ReadAsync(null, default)).Single(c => c.File.Id == shared.Id).CanClean.Should().BeFalse();

            // Installation establishes the intended game even for a previously unassigned file.
            var item = LibraryItem.Load(service.GetRequiredService<IConnection>().Db, shared.Id);
            await manager.InstallItem(item, a.LoadoutId);
            var update = (await catalog.ReadAsync(a.LoadoutId, default)).Single(c => c.File.Id == shared.Id);
            update.Next!.TargetGame.Should().Be(skyrim.Game.GameId);
            var result = await catalog.UpdateBatchAsync([update], removeOld: true, checkpoints: false, default);
            result.Removed.Should().Be(1);
            (await catalog.ReadAsync(b.LoadoutId, default)).Should().BeEmpty();
        }
        finally { folder.Delete(recursive: true); }
    }
}
