using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Workbench;
using NexusMods.Games.Larian.BaldursGate3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using Fallout = NexusMods.Games.CreationEngine.Fallout4.Fallout4;
using Skyrim = NexusMods.Games.CreationEngine.SkyrimSE.SkyrimSE;
using BannerlordGame = NexusMods.Games.MountAndBlade2Bannerlord.Bannerlord;
using BannerlordModules = NexusMods.Games.MountAndBlade2Bannerlord.Helpers;

namespace NexusMods.UI.Tests;

public sealed partial class GameSupportTests
{
    [Theory]
    [InlineData("SkyrimSE.exe")]
    [InlineData("Fallout4.exe")]
    [InlineData("bin/bg3_dx11.exe")]
    [InlineData("bin/Win64_Shipping_Client/Bannerlord.exe")]
    public async Task UpdatingTwoProfilesRemovesTheOldFileAndItsLoadOrderEntry(string exe)
    {
        await using var service = Open();
        var game = exe switch
        {
            "SkyrimSE.exe" => Find<Skyrim>(service),
            "Fallout4.exe" => Find<Fallout>(service),
            "bin/bg3_dx11.exe" => Find<BaldursGate3>(service),
            _ => Find<BannerlordGame>(service),
        };
        var bannerlord = game.Game.GameId == BannerlordGame.GameId;
        var bg3 = game.Game.GameId == BaldursGate3.GameId;
        await Seed(game, exe);
        if (bannerlord) await Seed(game, "Modules/Native/SubModule.xml", Manifest("Native", official: true));

        string Name(int version) => bannerlord ? $"Modules/Example/ModuleData/Example{version}.xml" :
            bg3 ? $"Example{version}.pak" : $"Data/Example{version}.esp";
        AbsolutePath Destination(int version) => game.Locations[bg3 ? Bg3Constants.ModsLocationId : LocationId.Game].Path.Combine(Name(version));
        var folder = Directory.CreateTempSubdirectory("NMA2 updates ");
        string Archive(int version)
        {
            var path = Path.Combine(folder.FullName, $"Example v{version}.0.zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            if (bannerlord)
            {
                using var xml = zip.CreateEntry("Modules/Example/SubModule.xml").Open();
                xml.Write(Encoding.UTF8.GetBytes(Manifest("Example", "Native")));
            }
            else if (!bg3)
            {
                // These games have no mod UUID. Only match archives with a stable shared asset.
                using var asset = zip.CreateEntry("Data/000Common.ini").Open();
                asset.Write("[Settings]"u8);
            }
            using var file = zip.CreateEntry(Name(version)).Open();
            file.Write(bannerlord ? "<data/>"u8.ToArray() : bg3 ? Pak("AllItems.pak") : Plugin(exe == "Fallout4.exe", false));
            return path;
        }

        try
        {
            var catalog = new VersionCatalog(service);
            var manager = service.GetRequiredService<ILoadoutManager>();
            var connection = service.GetRequiredService<IConnection>();
            var a = await manager.CreateLoadout(game, "Первая сборка");
            var b = await manager.CreateLoadout(game, "Вторая сборка");
            var releases = await catalog.AddArchivesAsync([Archive(1), Archive(2)], default, profile: a.LoadoutId);
            releases.Should().OnlyContain(release => release.TargetGame == game.Game.GameId);
            foreach (var profile in new[] { a, b })
                await manager.InstallItem(LibraryItem.Load(connection.Db, releases[0].Id), profile.LoadoutId);
            var sync = game.GetGame().Synchronizer;
            await sync.Synchronize(a.Rebase());
            Destination(1).FileExists.Should().BeTrue();
            var row = (await catalog.ReadAsync(a.LoadoutId, default)).Single(x => x.File.Id == releases[0].Id);
            row.Next.Should().NotBeNull();
            row.Next!.Id.Should().Be(releases[1].Id);
            var result = await catalog.UpdateBatchAsync([row], removeOld: true, checkpoints: false, default);
            result.Removed.Should().Be(1);
            LibraryItem.Load(connection.Db, releases[0].Id).IsValid().Should().BeFalse();
            LibraryLinkedLoadoutItem.FindByLibraryItem(connection.Db, releases[1].Id).Select(item => item.AsLoadoutItem().LoadoutId)
                .Should().BeEquivalentTo(new[] { a.LoadoutId, b.LoadoutId });
            foreach (var profile in new[] { a, b })
            {
                await sync.Synchronize(profile.Rebase());
                Destination(1).FileExists.Should().BeFalse();
                Destination(2).FileExists.Should().BeTrue();
                if (bannerlord)
                {
                    var order = await BannerlordModules.SinglePlayerLoadOrderAsync(service, NullLogger.Instance, profile.Rebase(), default);
                    order.Should().Equal("Native", "Example");
                }
                else if (bg3)
                {
                    var xml = await game.Locations.ToAbsolutePath(Bg3Constants.ModSettingsPath).ReadAllTextAsync();
                    xml.Split(AllItems).Should().HaveCount(2);
                }
                else
                {
                    var plugins = await (game.Locations[LocationId.AppData].Path / "plugins.txt").ReadAllTextAsync();
                    plugins.Should().Contain("*Example2.esp").And.NotContain("Example1.esp");
                }
            }
            await manager.DeactivateCurrentLoadout(game);
            Destination(2).FileExists.Should().BeFalse();
            folder.GetFiles().Should().HaveCount(2);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("bg3")]
    [InlineData("bannerlord")]
    public async Task DifferentModuleIdsCannotBeUpdatedByFilenameAlone(string game)
    {
        await using var service = Open();
        var folder = Directory.CreateTempSubdirectory("NMA2 identities ");
        try
        {
            string Archive(int version)
            {
                var path = Path.Combine(folder.FullName, $"Component v{version}.0.zip");
                using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
                using var file = zip.CreateEntry(game == "bg3" ? "Main.pak" : "SubModule.xml").Open();
                file.Write(game == "bg3" ? Pak(version == 1 ? "AllItems.pak" : "MoreSpellSlotsAndFeats.pak")
                    : Encoding.UTF8.GetBytes(Manifest("Different" + version, "Native")));
                return path;
            }
            var catalog = new VersionCatalog(service);
            var releases = await catalog.AddArchivesAsync([Archive(1), Archive(2)], default);
            releases[0].Info.Family.Should().StartWith("module/").And.NotBe(releases[1].Info.Family);
            (await catalog.ReadAsync(null, default)).Should().OnlyContain(row => row.Next == null);
        }
        finally { folder.Delete(recursive: true); }
    }
}
