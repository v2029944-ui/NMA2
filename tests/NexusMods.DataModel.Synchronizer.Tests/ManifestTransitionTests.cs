using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Backend;
using NexusMods.CrossPlatform;
using NexusMods.Games.Generic;
using NexusMods.Games.RedEngine;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Games.TestFramework;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;

namespace NexusMods.DataModel.Synchronizer.Tests;

public sealed class ManifestTransitionTests(ITestOutputHelper helper)
    : AIsolatedGameTest<ManifestTransitionTests, Cyberpunk2077Game>(helper)
{
    protected override IServiceCollection AddServices(IServiceCollection services)
        => base.AddServices(services)
            .AddOSInterop()
            .AddRuntimeDependencies()
            .AddGenericGameSupport()
            .AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.61"), stores: [GameStore.ManuallyAdded])
            .AddRedEngineGames();

    [Fact]
    public async Task AStoreManifestTakesPrecedenceAndRemovingItRestoresTheSameInstallationsBaseline()
    {
        Assert.IsType<UniversalStubbedGameLocator<Cyberpunk2077Game>>(GameInstallation.LocatorResult.Locator);
        var folder = GameInstallation.Locations[LocationId.Game].Path;
        Assert.Contains("NexusMods.Games.TestFramework-", folder.ToString());
        const string filename = "only-on-this-install.dat";
        var file = folder.Combine(filename);
        await file.WriteAllTextAsync("first");
        var profile = await CreateLoadout();
        await file.WriteAllTextAsync("local patch");
        await Synchronizer.ReindexState(GameInstallation);

        var path = new GamePath(LocationId.Game, filename);
        var empty = Array.Empty<PathPartPair>();
        var before = Synchronizer.BuildSyncTree(empty, empty, profile.Rebase());
        Assert.Equal(LoadoutSourceItemType.Game, before[path].SourceItemType);
        Assert.Equal(Assert.Single(LocalGameChange.All(Connection.Db)).Hash, before[path].Loadout.Hash);

        var id = LocatorId.From("StubbedGameState.zip");
        using (var tx = Connection.BeginTransaction())
        {
            tx.Add(profile, Loadout.LocatorIds, id);
            await tx.Commit();
        }
        var managed = Synchronizer.BuildSyncTree(empty, empty, profile.Rebase());
        Assert.False(managed.ContainsKey(path));

        using (var tx = Connection.BeginTransaction())
        {
            tx.Retract(profile, Loadout.LocatorIds, id);
            await tx.Commit();
        }
        var after = Synchronizer.BuildSyncTree(empty, empty, profile.Rebase());
        Assert.Equal(before[path].Loadout.Hash, after[path].Loadout.Hash);
        Assert.Equal("local patch", await file.ReadAllTextAsync());
    }
}
