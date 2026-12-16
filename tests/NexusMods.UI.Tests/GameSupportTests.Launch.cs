using System.Diagnostics;
using CliWrap;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Games.Larian.BaldursGate3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using Fallout = NexusMods.Games.CreationEngine.Fallout4.Fallout4;
using Skyrim = NexusMods.Games.CreationEngine.SkyrimSE.SkyrimSE;
using BannerlordGame = NexusMods.Games.MountAndBlade2Bannerlord.Bannerlord;

namespace NexusMods.UI.Tests;

public sealed partial class GameSupportTests
{
    private sealed class CaptureRunner : IProcessRunner
    {
        public Command? LastCommand { get; private set; }

        public Task<CommandResult> RunAsync(Command command, bool logOutput = false, CancellationToken cancellationToken = default)
        {
            LastCommand = command;
            return Task.FromResult(new CommandResult(0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        }

        public void Run(Command command, bool logOutput = false) => throw new NotSupportedException();
        public Task RunAsync(Process process, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("SkyrimSE.exe", null)]
    [InlineData("SkyrimSE.exe", "skse64_loader.exe")]
    [InlineData("Fallout4.exe", null)]
    [InlineData("Fallout4.exe", "f4se_loader.exe")]
    [InlineData("bin/bg3_dx11.exe", null)]
    [InlineData("bin/bg3.exe", null)]
    [InlineData("bin/Win64_Shipping_Client/Bannerlord.exe", null)]
    public async Task LaunchUsesTheExpectedProgramWithoutStartingRealProcesses(string exe, string? extender)
    {
        var capture = new CaptureRunner();
        await using var service = Open(capture);
        var game = exe switch
        {
            "SkyrimSE.exe" => Find<Skyrim>(service),
            "Fallout4.exe" => Find<Fallout>(service),
            "bin/Win64_Shipping_Client/Bannerlord.exe" => Find<BannerlordGame>(service),
            _ => Find<BaldursGate3>(service),
        };
        var expected = await Seed(game, exe);
        if (extender != null) expected = await Seed(game, extender);
        var bannerlord = game.Game.GameId == BannerlordGame.GameId;
        if (bannerlord)
        {
            await Seed(game, "Modules/Native/SubModule.xml", Manifest("Native", official: true));
            await Seed(game, "Modules/StoryMode/SubModule.xml", Manifest("StoryMode", "Native", official: true));
        }

        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Старт");
        var tool = service.GetServices<ITool>().OfType<IRunGameTool>().Single(t => t.GameIds.Contains(game.Game.GameId));
        switch (tool)
        {
            case RunGameTool<Skyrim> t: await t.Execute(profile.Rebase(), default, ["-test"]); break;
            case RunGameTool<Fallout> t: await t.Execute(profile.Rebase(), default, ["-test"]); break;
            case RunGameTool<BaldursGate3> t: await t.Execute(profile.Rebase(), default, ["-test"]); break;
            case RunGameTool<BannerlordGame> t: await t.Execute(profile.Rebase(), default, ["-test"]); break;
            default: throw new NotSupportedException();
        }
        var command = capture.LastCommand!;
        command.TargetFilePath.Should().Be(expected.ToString());
        command.WorkingDirPath.Should().Be(expected.Parent.ToString());
        command.Arguments.Should().Contain("-test");
        if (bannerlord) command.Arguments.Should().Contain("/singleplayer").And.Contain("_MODULES_*Native*StoryMode*_MODULES_");
    }
}
