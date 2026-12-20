using Microsoft.Extensions.DependencyInjection;
using NexusMods.Backend;
using NexusMods.CrossPlatform;
using NexusMods.Games.Generic;
using NexusMods.Games.RedEngine;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Games.TestFramework;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;

namespace NexusMods.DataModel.Tests;

public sealed class ChangedGameOriginalTests(ITestOutputHelper helper)
    : AIsolatedGameTest<ChangedGameOriginalTests, Cyberpunk2077Game>(helper)
{
    protected override IServiceCollection AddServices(IServiceCollection services)
        => base.AddServices(services)
            .AddOSInterop()
            .AddRuntimeDependencies()
            .AddGenericGameSupport()
            .AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.61"), stores: [GameStore.ManuallyAdded])
            .AddRedEngineGames();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExternalReplacementOfAnOverriddenGameFileStopsReset(bool unmanage)
    {
        var folder = GameInstallation.Locations[LocationId.Game].Path;
        Assert.Contains("NexusMods.Games.TestFramework-", folder.ToString());
        var file = folder.Combine("bin/original.txt");
        file.Parent.CreateDirectory();
        await file.WriteAllTextAsync("game v1");
        var profile = await CreateLoadout();
        await Synchronizer.Synchronize(profile);
        using (var tx = Connection.BeginTransaction())
        {
            await AddModAsync(tx, ["bin/original.txt"], profile, "Replacement");
            await tx.Commit();
        }
        await Synchronizer.Synchronize(profile.Rebase());
        Assert.Equal("bin/original.txt", await file.ReadAllTextAsync());
        await file.WriteAllTextAsync("store update v2");

        var failure = await Record.ExceptionAsync(async () =>
        {
            if (unmanage) await LoadoutManager.UnManage(GameInstallation, runGc: false);
            else await Synchronizer.ResetToOriginalGameState(GameInstallation, []);
        });
        Assert.Equal("store update v2", await file.ReadAllTextAsync());
        Assert.NotNull(failure);
        Assert.IsType<IOException>(failure.GetBaseException());
        Assert.Contains("original.txt", failure.GetBaseException().Message);
        Assert.True(profile.Rebase().IsValid());
        Assert.True(LoadoutManager.GetCurrentlyActiveLoadout(GameInstallation).HasValue);
    }
}
