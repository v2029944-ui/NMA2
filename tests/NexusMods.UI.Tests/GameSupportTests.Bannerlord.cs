using System.Collections.Frozen;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Diagnostics.Emitters;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using BannerlordModules = NexusMods.Games.MountAndBlade2Bannerlord.Helpers;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using BannerlordGame = NexusMods.Games.MountAndBlade2Bannerlord.Bannerlord;

namespace NexusMods.UI.Tests;

public sealed partial class GameSupportTests
{
    private static string Manifest(string id, string? requires = null, bool official = false, string category = "Singleplayer")
    {
        var dependency = requires == null ? "" : $"""<DependedModule Id="{requires}" DependentVersion="v1.3.0" />""";
        var type = official ? "Official" : "Community";
        return $"""
            <Module>
                <Id value="{id}" />
                <Name value="{id}" />
                <Version value="v1.3.0" />
                <ModuleType value="{type}" />
                <ModuleCategory value="{category}" />
                <DependedModules>{dependency}</DependedModules>
            </Module>
            """;
    }

    [Fact]
    public async Task BannerlordDiscoversInstalledModulesAndLaunchesOnlyEnabledSinglePlayerModules()
    {
        await using var service = Open();
        var game = Find<BannerlordGame>(service);
        await Seed(game, "bin/Win64_Shipping_Client/Bannerlord.exe");
        var native = await Seed(game, "Modules/Native/SubModule.xml", Manifest("Native", official: true));
        await Seed(game, "Modules/SandBoxCore/SubModule.xml", Manifest("SandBoxCore", "Native", official: true));
        await Seed(game, "Modules/Multiplayer/SubModule.xml", Manifest("Multiplayer", "Native", true, "Multiplayer"));
        var save = game.Locations[LocationId.Saves].Path / "character.sav";
        save.Parent.CreateDirectory();
        await save.WriteAllTextAsync("original save");
        var logger = NullLogger.Instance;
        var official = BannerlordModules.InstalledGameModules(game, logger, default);
        official.Select(m => m.Id).Should().Equal("Native", "SandBoxCore");
        official[0].Version.ToString().Should().Contain("1.3.0");
        var manager = service.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Одиночная игра");
        var sync = game.GetGame().Synchronizer;
        var mod = await Install(service, profile.LoadoutId,
            ("Wrapper/Modules/Addon/SubModule.xml", Encoding.UTF8.GetBytes(Manifest("Addon", "Library"))),
            ("Wrapper/Modules/Library/SubModule.xml", Encoding.UTF8.GetBytes(Manifest("Library", "SandBoxCore"))),
            ("Wrapper/Modules/Library/ModuleData/example.xml", "<data/>"u8.ToArray()),
            ("Wrapper/Modules/Library/bin/Win64_Shipping_Client/Library.dll", "PC"u8.ToArray()),
            ("Wrapper/Modules/Library/bin/Gaming.Desktop.x64_Shipping_Client/Library.dll", "Xbox"u8.ToArray()),
            ("Wrapper/Modules/Online/SubModule.xml", Encoding.UTF8.GetBytes(Manifest("Online", "Native", category: "Multiplayer"))));
        Task<string[]> Order() => BannerlordModules.SinglePlayerLoadOrderAsync(service, logger, profile.Rebase(), default);
        (await Order()).Should().Equal("Native", "SandBoxCore", "Library", "Addon");
        await sync.Synchronize(profile.Rebase());
        var modules = game.Locations[LocationId.Game].Path / "Modules";
        var client = modules.Combine("Library/bin/Win64_Shipping_Client/Library.dll");
        (await client.ReadAllTextAsync()).Should().Be("PC");
        modules.Combine("Library/bin/Gaming.Desktop.x64_Shipping_Client/Library.dll").FileExists.Should().BeFalse();
        modules.Combine("Library/ModuleData/example.xml").FileExists.Should().BeTrue();
        (await Order()).Should().Equal("Native", "SandBoxCore", "Library", "Addon");
        await Disable(service, mod);
        (await Order()).Should().Equal("Native", "SandBoxCore");
        await save.WriteAllTextAsync("new save");
        await sync.Synchronize(profile.Rebase());
        client.FileExists.Should().BeFalse();
        await manager.DeactivateCurrentLoadout(game);
        (await native.ReadAllTextAsync()).Should().Be(Manifest("Native", official: true));
        (await save.ReadAllTextAsync()).Should().Be("new save");
    }

    [Fact]
    public async Task BannerlordReadsBareModuleAndBlocksLaunchWhenDependencyIsMissing()
    {
        await using var service = Open();
        var game = Find<BannerlordGame>(service);
        await Seed(game, "bin/Win64_Shipping_Client/Bannerlord.exe");
        await Seed(game, "Modules/Native/SubModule.xml", Manifest("Native", official: true));
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        var group = await Install(service, profile.LoadoutId, ("SubModule.xml", Encoding.UTF8.GetBytes(Manifest("Startup", "Prerequisite"))),
            ("ModuleData/example.xml", "<data/>"u8.ToArray()),
            ("bin/Gaming.Desktop.x64_Shipping_Client/Startup.dll", "shared"u8.ToArray()));
        var order = () => BannerlordModules.SinglePlayerLoadOrderAsync(service, NullLogger.Instance, profile.Rebase(), default);
        await FluentActions.Awaiting(order).Should().ThrowAsync<InvalidDataException>().WithMessage("*Prerequisite*");
        var emitter = game.GetGame().DiagnosticEmitters.OfType<ILoadoutDiagnosticEmitter>()
            .Single(d => d.GetType().Name == "BannerlordDiagnosticEmitter");
        var sync = game.GetGame().Synchronizer;
        async Task<int> IssueCount()
        {
            var current = profile.Rebase();
            var tree = await sync.BuildSyncTree(current);
            return (await emitter.Diagnose(current, tree.ToFrozenDictionary(), default).ToArrayAsync()).Length;
        }
        (await IssueCount()).Should().BePositive();
        await game.GetGame().Synchronizer.Synchronize(profile.Rebase());
        var startup = game.Locations[LocationId.Game].Path.Combine("Modules/Startup");
        startup.Combine("ModuleData/example.xml").FileExists.Should().BeTrue();
        startup.Combine("bin/Win64_Shipping_Client/Startup.dll").FileExists.Should().BeTrue();
        startup.Combine("bin/Gaming.Desktop.x64_Shipping_Client/Startup.dll").FileExists.Should().BeFalse();
        await Disable(service, group);
        (await IssueCount()).Should().Be(0);
    }

    [Fact]
    public async Task BannerlordDoesNotInventBaseModules()
    {
        await using var service = Open();
        var game = Find<BannerlordGame>(service);
        await Seed(game, "bin/Win64_Shipping_Client/Bannerlord.exe");
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        var order = () => BannerlordModules.SinglePlayerLoadOrderAsync(service, NullLogger.Instance, profile.Rebase(), default);
        await FluentActions.Awaiting(order).Should().ThrowAsync<InvalidDataException>();
    }

    [Fact]
    public async Task BannerlordRejectsCyclicModulesBeforeLaunch()
    {
        await using var service = Open();
        var game = Find<BannerlordGame>(service);
        await Seed(game, "bin/Win64_Shipping_Client/Bannerlord.exe");
        await Seed(game, "Modules/Native/SubModule.xml", Manifest("Native", official: true));
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        await Install(service, profile.LoadoutId,
            ("Modules/First/SubModule.xml", Encoding.UTF8.GetBytes(Manifest("First", "Second"))),
            ("Modules/Second/SubModule.xml", Encoding.UTF8.GetBytes(Manifest("Second", "First"))));
        var order = () => BannerlordModules.SinglePlayerLoadOrderAsync(service, NullLogger.Instance, profile.Rebase(), default);
        await FluentActions.Awaiting(order).Should().ThrowAsync<InvalidDataException>().WithMessage("*First*");
    }

    [Fact]
    public async Task BannerlordUsesTheActiveStoresExtenderAndRestoresNormalStartup()
    {
        var capture = new CaptureRunner();
        await using var service = Open(capture);
        var game = Find<BannerlordGame>(service);
        const string pc = "bin/Win64_Shipping_Client/";
        const string xbox = "bin/Gaming.Desktop.x64_Shipping_Client/";
        const string blse = "Bannerlord.BLSE.Standalone.exe";
        var standard = await Seed(game, pc + "Bannerlord.exe");
        await Seed(game, "Modules/Native/SubModule.xml", Manifest("Native", official: true));
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "BLSE");
        var group = await Install(service, profile.LoadoutId,
            ("Package/" + pc + blse, "win"u8.ToArray()),
            ("Package/" + pc + "Bannerlord.BLSE.Shared.dll", "lib"u8.ToArray()),
            ("Package/" + xbox + blse, "xbox"u8.ToArray()));
        var sync = game.GetGame().Synchronizer;
        await sync.Synchronize(profile.Rebase());
        var root = game.Locations[LocationId.Game].Path;
        var tool = service.GetServices<ITool>().OfType<RunGameTool<BannerlordGame>>().Single();
        await tool.Execute(profile.Rebase(), default, []);
        capture.LastCommand!.TargetFilePath.Should().Be(root.Combine(pc + blse).ToString());
        root.Combine(pc + "Bannerlord.BLSE.Shared.dll").FileExists.Should().BeTrue();
        root.Combine(xbox + blse).FileExists.Should().BeFalse();
        await Disable(service, group);
        await sync.Synchronize(profile.Rebase());
        await tool.Execute(profile.Rebase(), default, []);
        capture.LastCommand!.TargetFilePath.Should().Be(standard.ToString());
        root.Combine(pc + blse).FileExists.Should().BeFalse();
    }
}
