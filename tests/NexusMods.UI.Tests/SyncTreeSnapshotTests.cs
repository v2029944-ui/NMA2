using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class SyncTreeSnapshotTests
{
    private static readonly GamePath PathInGame = new(LocationId.Game, "archive/pc/mod/dawn.archive");

    [Fact]
    public async Task EachCheckUsesItsOwnDiskStateAndMutableTree()
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        using var catalog = new VersionCatalog(services);
        var game = NmaFixture.Game(services);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var connection = services.GetRequiredService<IConnection>();
        var profile = await manager.CreateLoadout(game, "Valley");
        var archive = VersionCatalogTests.Archive(fixture.Root, "Dawn", "1.0", "dawn");
        var file = Assert.Single(await catalog.AddArchivesAsync([archive], default));
        await manager.InstallItem(LibraryItem.Load(connection.Db, file.Id), profile.LoadoutId);
        var current = profile.Rebase();
        var sync = game.GetGame().Synchronizer;
        PathPartPair[] empty = [];
        var first = sync.BuildSyncTree(empty, empty, current);
        var installed = first[PathInGame];
        Assert.True(installed.HaveLoadout);
        Assert.False(installed.HaveDisk);
        Assert.False(installed.HavePrevious);
        first.Clear();

        PathPartPair[] disk = [new(PathInGame, installed.Loadout)];
        var second = sync.BuildSyncTree(disk, empty, current);
        Assert.True(second[PathInGame].HaveDisk);
        Assert.Equal(installed.Loadout.Hash, second[PathInGame].Disk.Hash);
        Assert.False(second[PathInGame].HavePrevious);
        sync.ProcessSyncTree(second);

        var third = sync.BuildSyncTree(empty, disk, current);
        Assert.NotSame(first, second);
        Assert.NotSame(second, third);
        Assert.Empty(first);
        Assert.False(third[PathInGame].HaveDisk);
        Assert.True(third[PathInGame].HavePrevious);
        Assert.Equal(installed.Loadout.Hash, third[PathInGame].Previous.Hash);
        Assert.Equal(installed.Loadout.Hash, third[PathInGame].Loadout.Hash);
        Assert.True(second[PathInGame].HaveDisk);
    }

    [Fact]
    public async Task SwitchingProfilesInstallingAndRemovingCannotReplayAnOldSelection()
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        using var catalog = new VersionCatalog(services);
        var game = NmaFixture.Game(services);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var connection = services.GetRequiredService<IConnection>();
        var north = await manager.CreateLoadout(game, "North");
        var south = await manager.CreateLoadout(game, "South");
        var archive = VersionCatalogTests.Archive(fixture.Root, "Dawn", "1.0", "dawn");
        var file = Assert.Single(await catalog.AddArchivesAsync([archive], default));
        var sync = game.GetGame().Synchronizer;
        PathPartPair[] empty = [];
        bool IncludesMod(LoadoutId id) =>
            sync.BuildSyncTree(empty, empty, Loadout.Load(connection.Db, id)).ContainsKey(PathInGame);

        Assert.False(IncludesMod(north.LoadoutId));
        await manager.InstallItem(LibraryItem.Load(connection.Db, file.Id), north.LoadoutId);
        Assert.True(IncludesMod(north.LoadoutId));
        Assert.False(IncludesMod(south.LoadoutId));
        Assert.True(IncludesMod(north.LoadoutId));

        var group = Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(connection.Db, file.Id));
        await manager.RemoveItems([group.AsLoadoutItemGroup().LoadoutItemGroupId]);
        Assert.False(IncludesMod(north.LoadoutId));
        await manager.InstallItem(LibraryItem.Load(connection.Db, file.Id), south.LoadoutId);
        Assert.True(IncludesMod(south.LoadoutId));
        Assert.False(IncludesMod(north.LoadoutId));
    }
}
