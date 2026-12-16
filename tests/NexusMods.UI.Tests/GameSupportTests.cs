using System.IO.Compression;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Workbench;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;
using Skyrim = NexusMods.Games.CreationEngine.SkyrimSE.SkyrimSE;
using Fallout = NexusMods.Games.CreationEngine.Fallout4.Fallout4;
using BG3 = NexusMods.Games.Larian.BaldursGate3.BaldursGate3;
using BannerlordGame = NexusMods.Games.MountAndBlade2Bannerlord.Bannerlord;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed partial class GameSupportTests
{
    private static ServiceProvider Open(NexusMods.Sdk.IProcessRunner? processRunner = null)
    {
        var services = Startup.AddTestServices(new ServiceCollection().AddLogging(),
            $"NMA2-Games-{Guid.NewGuid():N}", inMemory: true, GameStore.ManuallyAdded);
        if (processRunner != null) services.AddSingleton(processRunner);
        GameStore[] stores = [GameStore.ManuallyAdded];
        return services.AddUniversalGameLocator<Skyrim>(new Version("1.6.1170"), stores: stores)
            .AddUniversalGameLocator<Fallout>(new Version("1.10.163"), stores: stores)
            .AddUniversalGameLocator<BG3>(new Version("4.1"), stores: stores)
            .AddUniversalGameLocator<BannerlordGame>(new Version("1.2.12"), stores: stores)
            .BuildServiceProvider();
    }

    private static GameInstallation Find<T>(IServiceProvider services) where T : IGame
    {
        var installation = services.GetRequiredService<IGameRegistry>().LocateGameInstallations()
            .Single(i => i.LocatorResult.Locator is UniversalStubbedGameLocator<T>);
        var fs = installation.LocatorResult.Path.FileSystem;
        foreach (var path in new[] { KnownPath.LocalApplicationDataDirectory, KnownPath.MyDocumentsDirectory, KnownPath.MyGamesDirectory })
            fs.GetKnownPath(path).InFolder(fs.GetKnownPath(KnownPath.HomeDirectory)).Should().BeTrue("game tests use isolated data");
        return installation;
    }

    private static async Task<AbsolutePath> Seed(GameInstallation game, string name, string data = "fixture")
    {
        var path = game.Locations[LocationId.Game].Path.Combine(name);
        path.Parent.CreateDirectory();
        await path.WriteAllTextAsync(data);
        return path;
    }

    [Theory]
    [InlineData("SkyrimSE.exe", "Skyrim Special Edition")]
    [InlineData("Fallout4.exe", "Fallout 4")]
    [InlineData("bin/bg3.exe", "Baldur's Gate 3")]
    [InlineData("bin/bg3_dx11.exe", "Baldur's Gate 3")]
    [InlineData("Launcher/LariLauncher.exe", "Baldur's Gate 3")]
    [InlineData("bin/Win64_Shipping_Client/Bannerlord.exe", "Mount & Blade II: Bannerlord")]
    [InlineData("bin/Win64_Shipping_Client/TaleWorlds.MountAndBlade.Launcher.exe", "Mount & Blade II: Bannerlord")]
    public async Task ManualFoldersRecognizeGameAndRejectEmptyDirectory(string exe, string title)
    {
        await using var service = Startup.AddTestServices(new ServiceCollection().AddLogging(),
            $"NMA2-Discovery-{Guid.NewGuid():N}", inMemory: true, GameStore.ManuallyAdded).BuildServiceProvider();
        var games = service.GetServices<IGameData>().OfType<IGame>().DistinctBy(g => g.GameId).ToArray();
        games.Should().HaveCount(6);
        var game = games.Single(g => g.DisplayName == title);
        var manual = service.GetRequiredService<IManualGameFolders>();
        var temp = Directory.CreateTempSubdirectory("NMA2 выбор игры ");
        try
        {
            var folder = service.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(temp.FullName);
            (await manual.RememberAsync(game, folder)).Status.Should().Be(GameFolderStatus.Invalid);
            var primary = folder.Combine(exe);
            primary.Parent.CreateDirectory();
            await primary.WriteAllTextAsync("fixture only");
            (await manual.RememberAsync(game, folder)).Status.Should().Be(GameFolderStatus.Saved);
            var saved = service.GetRequiredService<IGameRegistry>().LocateGameInstallations().Single(i => i.Game.GameId == game.GameId);
            saved.Locations.ToAbsolutePath(game.GetPrimaryFile(saved)).Should().Be(primary);
            (await manual.ForgetAsync(saved)).Status.Should().Be(GameFolderStatus.Forgotten);
            (await primary.ReadAllTextAsync()).Should().Be("fixture only");
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public async Task SkyrimGogUsesSeparatePreferencesAndPluginList()
    {
        await using var service = Open();
        var game = Find<Skyrim>(service);
        var folder = game.LocatorResult.Path.FileSystem.GetKnownPath(KnownPath.LocalApplicationDataDirectory);
        game.Locations[LocationId.AppData].Path.Should().Be(folder / "Skyrim Special Edition");
        await Seed(game, "Galaxy64.dll");
        service.GetRequiredService<IGameRegistry>().ClearCache();
        game = Find<Skyrim>(service);
        game.Locations[LocationId.AppData].Path.Should().Be(folder / "Skyrim Special Edition GOG");
        game.Locations[LocationId.Preferences].Path.FileName.ToString().Should().Be("Skyrim Special Edition GOG");
    }

    [Theory]
    [InlineData(false, "EOSSDK-Win64-Shipping.dll", "Skyrim Special Edition EPIC")]
    [InlineData(false, "appxmanifest.xml", "Skyrim Special Edition MS")]
    [InlineData(true, "EOSSDK-Win64-Shipping.dll", "Fallout4 EPIC")]
    [InlineData(true, "appxmanifest.xml", "Fallout4 MS")]
    [InlineData(true, "Galaxy64.dll", "Fallout4")]
    public async Task ManualCreationEngineFoldersUseTheCorrectEdition(bool fallout, string marker, string name)
    {
        await using var service = Open();
        GameInstallation Locate() => fallout ? Find<Fallout>(service) : Find<Skyrim>(service);
        await Seed(Locate(), marker);
        service.GetRequiredService<IGameRegistry>().ClearCache();
        var game = Locate();
        game.Locations[LocationId.AppData].Path.FileName.ToString().Should().Be(name);
        game.Locations[LocationId.Preferences].Path.FileName.ToString().Should().Be(name);
    }
}
