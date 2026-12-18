using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.Abstractions.Games.FileHashes.Models;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Steam.Values;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class HashSnapshotTests
{
    // The standard game stub loads two archives into its own in-memory database.
    // Expose the current snapshot after adding a manifest on that connection.
    private sealed class UpdatingHashes(IServiceProvider provider, IFileStore store, TemporaryFileManager manager)
        : StubbedFileHasherService(provider, store, manager), IFileHashesService
    {
        IDb IFileHashesService.Current => Current.Connection.Db;
    }

    [Fact]
    public async Task NewGameManifestTakesEffectWithoutAProfileEdit()
    {
        using var fixture = new NmaFixture();
        await using var services = Startup.AddTestServices(new ServiceCollection().AddLogging(), fixture.Root.Name, true,
                GameStore.Steam)
            .AddSingleton<IFileHashesService, UpdatingHashes>()
            .BuildServiceProvider();
        services.GetServices<IGameLocator>().OfType<UniversalStubbedGameLocator<Cyberpunk2077Game>>().Single()
            .LocatorIds = [LocatorId.From("3976631895")];
        var game = NmaFixture.Game(services);
        var sync = game.GetGame().Synchronizer;
        var hashes = services.GetRequiredService<IFileHashesService>();
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        var connection = services.GetRequiredService<IConnection>();
        var db = connection.Db;
        var initial = hashes.Current;
        var file = PathHashRelation.All(initial).First();
        var path = new GamePath(LocationId.Game, file.Path);
        PathPartPair[] empty = [];
        var before = sync.BuildSyncTree(empty, empty, profile);
        Assert.False(before.ContainsKey(path));

        using var tx = initial.Connection.BeginTransaction();
        _ = new SteamManifest.New(tx)
        {
            AppId = AppId.From(1091500),
            DepotId = DepotId.From(1091501),
            ManifestId = ManifestId.From(3976631895),
            Name = "Game",
            FilesIds = [file.Id],
        };
        await tx.Commit();

        Assert.Same(db, connection.Db);
        Assert.NotSame(initial, hashes.Current);
        Assert.Single(SteamManifest.FindByManifestId(hashes.Current, ManifestId.From(3976631895)));
        var after = sync.BuildSyncTree(empty, empty, profile);
        Assert.True(after.ContainsKey(path));
        Assert.Equal(LoadoutSourceItemType.Game, after[path].SourceItemType);
        Assert.Equal(file.Hash.XxHash3, after[path].Loadout.Hash);
        Assert.Equal(file.Hash.Size, after[path].Loadout.Size);
        Assert.False(before.ContainsKey(path));
    }
}
