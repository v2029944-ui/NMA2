using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using Skyrim = NexusMods.Games.CreationEngine.SkyrimSE.SkyrimSE;

namespace NexusMods.UI.Tests;

public sealed partial class GameSupportTests
{
    [Fact]
    public async Task DecliningOrderAtLaunchPreventsProcessStartAndDiskWrites()
    {
        var capture = new CaptureRunner();
        await using var service = Open(capture);
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        await Install(service, profile.LoadoutId, ("A.esp", Plugin(false, false)));
        var manager = service.GetRequiredService<IToolManager>();
        var reviewed = Assert.IsAssignableFrom<IReviewedToolManager>(manager);
        var tool = manager.GetTools(profile).OfType<IRunGameTool>().First();
        var calls = 0;
        await reviewed.RunReviewedAsync(tool, profile, service.GetRequiredService<IJobMonitor>(), plan =>
        {
            calls++;
            Assert.Equal("A.esp", Assert.Single(plan.Positions).Name);
            return Task.FromResult(false);
        }, CancellationToken.None);
        Assert.Equal(1, calls);
        Assert.Null(capture.LastCommand);
        Assert.False(game.Locations[LocationId.AppData].Path.Combine("plugins.txt").FileExists);
        Assert.False(game.Locations[LocationId.Game].Path.Combine("Data/A.esp").FileExists);
    }
}
