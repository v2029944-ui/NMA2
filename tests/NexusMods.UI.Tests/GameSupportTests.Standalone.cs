using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Games.Larian.BaldursGate3;
using NexusMods.App.UI.Workbench;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using Fallout = NexusMods.Games.CreationEngine.Fallout4.Fallout4;
using Skyrim = NexusMods.Games.CreationEngine.SkyrimSE.SkyrimSE;

namespace NexusMods.UI.Tests;

public sealed partial class GameSupportTests
{
    [Theory]
    [InlineData("AllItems.pak", "bin/bg3.exe")]
    [InlineData("Weather.ESP", "SkyrimSE.exe")]
    [InlineData("Library.esm", "Fallout4.exe")]
    [InlineData("Light.esl", "SkyrimSE.exe")]
    [InlineData("Archive.bsa", "SkyrimSE.exe")]
    [InlineData("Archive.ba2", "Fallout4.exe")]
    public async Task LibraryInstallsStandaloneFilesOnlyInTheirGameFolder(string name, string exe)
    {
        await using var service = Open();
        var bg3 = exe.StartsWith("bin/");
        var fallout = exe == "Fallout4.exe";
        var game = bg3 ? Find<BaldursGate3>(service) : fallout ? Find<Fallout>(service) : Find<Skyrim>(service);
        await Seed(game, exe);
        var manager = service.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Отдельные файлы");
        var folder = Directory.CreateTempSubdirectory("NMA2 файлы ");
        try
        {
            var source = service.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(Path.Combine(folder.FullName, name));
            var contents = bg3 ? Pak(name) : name.StartsWith("Archive") ? "asset"u8.ToArray() : Plugin(fallout, name.EndsWith(".esm"));
            await source.WriteAllBytesAsync(contents);
            var local = await service.GetRequiredService<ILibraryService>().AddLocalFile(source);
            var accepted = game.GetGame().LibraryItemInstallers.OfType<IStandaloneFileInstaller>().Single();
            accepted.IsSupportedLibraryFile(local.AsLibraryFile()).Should().BeTrue();
            accepted.Extensions.Select(e => e.ToString()).Should().Contain(Path.GetExtension(name).ToLowerInvariant());
            if (bg3)
            {
                var release = (await new VersionCatalog(service).ReadAsync(profile.LoadoutId, default)).Single(r => r.File.Id.Value == local.Id);
                release.File.Info.Name.Should().Be("AllItems");
                release.File.Info.Version.Should().Be("1.0.0.0");
                release.File.Info.Family.Should().Contain(AllItems.ToUpperInvariant());
            }
            var installed = await manager.InstallItem(LibraryItem.Load(service.GetRequiredService<IConnection>().Db, local.Id), profile.LoadoutId);
            installed.LoadoutItemGroup.Should().NotBeNull();
            var destination = bg3 ? game.Locations[Bg3Constants.ModsLocationId].Path / name
                : game.Locations[LocationId.Game].Path / "Data" / name;
            var sync = game.GetGame().Synchronizer;
            await sync.Synchronize(profile.Rebase());
            (await destination.ReadAllBytesAsync()).Should().Equal(contents);
            if (bg3)
                (await game.Locations.ToAbsolutePath(Bg3Constants.ModSettingsPath).ReadAllTextAsync()).Should().Contain(AllItems);
            else if (!name.StartsWith("Archive"))
                (await (game.Locations[LocationId.AppData].Path / "plugins.txt").ReadAllTextAsync()).Should().Contain("*" + name);
            await Disable(service, installed.LoadoutItemGroup!.Value);
            await sync.Synchronize(profile.Rebase());
            destination.FileExists.Should().BeFalse();
            (await source.ReadAllBytesAsync()).Should().Equal(contents);
        }
        finally { folder.Delete(recursive: true); }
    }
}
