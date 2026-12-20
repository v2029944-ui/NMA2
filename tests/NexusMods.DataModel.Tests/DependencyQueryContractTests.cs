using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Backend;
using NexusMods.CrossPlatform;
using NexusMods.Games.Generic;
using NexusMods.Games.RedEngine;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Games.TestFramework;
using NexusMods.Hashing.xxHash3;
using NexusMods.HyperDuck;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;

namespace NexusMods.DataModel.Tests;

public sealed class DependencyQueryContractTests(ITestOutputHelper helper)
    : AIsolatedGameTest<DependencyQueryContractTests, Cyberpunk2077Game>(helper)
{
    private static readonly GamePath PathInGame = new(LocationId.Game, "mod/dupe.dat");

    protected override IServiceCollection AddServices(IServiceCollection services)
        => base.AddServices(services)
            .AddOSInterop()
            .AddRuntimeDependencies()
            .AddGenericGameSupport()
            .AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.61"), stores: [GameStore.ManuallyAdded])
            .AddRedEngineGames();

    private static (EntityId, EntityId, EntityId, bool, bool)[] Conflicts(IDb db, LoadoutId id) =>
        db.Connection.Query<(EntityId, EntityId, EntityId, bool, bool)>(
            $"""
             SELECT Winner.LoadoutItemId, Conflicts[-1].LoadoutItemId, Losers[1].LoadoutItemId,
                    Winner.PriorityId IS NULL, Losers[1].PriorityId IS NULL
             FROM synchronizer.ConflictingPaths({db}) WHERE Loadout = {id}
             """).ToArray();

    private static (EntityId, long, EntityId, EntityId, long, long)[] Groups(IDb db, LoadoutId id) =>
        db.Connection.Query<(EntityId, long, EntityId, EntityId, long, long)>(
            $"""
             SELECT Target, Index, Prev, Next, len(WinningFiles), len(LosingFiles)
             FROM synchronizer.PriorityGroups({db}) WHERE Loadout = {id} ORDER BY Index
             """).ToArray();

    private static void AssertWinner(IDb db, LoadoutId id, EntityId file, EntityId parent, Hash hash, Size size)
    {
        var leaf = db.Connection.Query<(EntityId, EntityId, Hash, Size, bool)>(
            $"SELECT Id, Parent, Hash, Size, IsDeleted FROM synchronizer.WinningLeafLoadoutItem({db}) WHERE Loadout = {id}");
        Assert.Equal((file, parent, hash, size, false), Assert.Single(leaf.ToArray()));
        var final = db.Connection.Query<(EntityId, Hash, Size, LocationId, RelativePath, string)>(
            $"SELECT Id, Hash, Size, Path.Location, Path.Path, ItemType::VARCHAR FROM synchronizer.WinningFiles({db}) WHERE Loadout = {id}");
        Assert.Equal((file, hash, size, PathInGame.LocationId, PathInGame.Path, "Loadout"), Assert.Single(final.ToArray()));
    }

    [Fact]
    public async Task TiesFollowTargetOrderAcrossCollectionsAndHistoricalSnapshots()
    {
        var profile = await CreateLoadout();
        var a = (await CreateCollection(profile, "A")).AsLoadoutItemGroup().LoadoutItemGroupId;
        var b = (await CreateCollection(profile, "B")).AsLoadoutItemGroup().LoadoutItemGroupId;
        using var tx = Connection.BeginTransaction();
        var first = AddEmptyGroup(tx, profile, "v1", a);
        var second = AddEmptyGroup(tx, profile, "v2", b);
        // Create priority records and files in the opposite order to the groups.
        var p2 = new LoadoutItemGroupPriority.New(tx) { LoadoutId = profile, TargetId = second, Priority = ConflictPriority.From(20) };
        var p1 = new LoadoutItemGroupPriority.New(tx) { LoadoutId = profile, TargetId = first, Priority = ConflictPriority.From(20) };
        var f2 = AddFile(tx, profile, second, PathInGame, "second", out var h2, out var s2);
        var f1 = AddFile(tx, profile, first, PathInGame, "first", out var h1, out var s1);
        var commit = await tx.Commit();
        var snapshot = commit.Db;
        var g1 = commit[first.Value];
        var g2 = commit[second.Value];
        var firstFile = commit[f1.Value];
        var secondFile = commit[f2.Value];
        Assert.True(g2.Value > g1.Value);
        Assert.True(firstFile.Value > secondFile.Value);

        void VerifyTie()
        {
            AssertWinner(snapshot, profile, secondFile, g2, h2, s2);
            Assert.Equal((secondFile, secondFile, firstFile, false, false), Assert.Single(Conflicts(snapshot, profile)));
            Assert.Collection(Groups(snapshot, profile),
                row => Assert.Equal((g1, 1L, default(EntityId), commit[p2.Id], 0L, 1L), row),
                row => Assert.Equal((g2, 2L, commit[p1.Id], default(EntityId), 1L, 0L), row));
        }

        VerifyTie();
        await DisableItem(b.Value);
        AssertWinner(Connection.Db, profile, firstFile, g1, h1, s1);
        Assert.Empty(Conflicts(Connection.Db, profile));
        Assert.Equal((g1, 1L, default(EntityId), default(EntityId), 0L, 0L), Assert.Single(Groups(Connection.Db, profile)));
        VerifyTie();

        await EnableItem(b.Value);
        using var change = Connection.BeginTransaction();
        change.Add(commit[p1.Id], LoadoutItemGroupPriority.Priority, ConflictPriority.From(30));
        await change.Commit();
        AssertWinner(Connection.Db, profile, firstFile, g1, h1, s1);
        Assert.Equal((firstFile, firstFile, secondFile, false, false), Assert.Single(Conflicts(Connection.Db, profile)));
        VerifyTie();
    }

    [Fact]
    public async Task BothVersionsInOneGroupCountOnceAndHigherFileIdWins()
    {
        var profile = await CreateLoadout();
        using var tx = Connection.BeginTransaction();
        var group = AddEmptyGroup(tx, profile, "Versions");
        _ = new LoadoutItemGroupPriority.New(tx) { LoadoutId = profile, TargetId = group, Priority = ConflictPriority.From(1) };
        var old = AddFile(tx, profile, group, PathInGame, "old", out _, out _);
        var current = AddFile(tx, profile, group, PathInGame, "latest", out var hash, out var size);
        var commit = await tx.Commit();
        var winner = commit[current.Value];
        var loser = commit[old.Value];
        Assert.True(winner.Value > loser.Value);
        AssertWinner(commit.Db, profile, winner, commit[group.Value], hash, size);
        Assert.Equal((winner, winner, loser, false, false), Assert.Single(Conflicts(commit.Db, profile)));
        Assert.Equal((commit[group.Value], 1L, default(EntityId), default(EntityId), 1L, 1L),
            Assert.Single(Groups(commit.Db, profile)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingPriorityCountsAsZeroAndStaysVisibleWithoutAnEditableRow(bool missingWins)
    {
        var profile = await CreateLoadout();
        using var tx = Connection.BeginTransaction();
        var first = AddEmptyGroup(tx, profile, "first");
        var second = AddEmptyGroup(tx, profile, "second");
        var ranked = missingWins ? first : second;
        _ = new LoadoutItemGroupPriority.New(tx) { LoadoutId = profile, TargetId = ranked, Priority = ConflictPriority.From(0) };
        var old = AddFile(tx, profile, first, PathInGame, "first", out _, out _);
        var current = AddFile(tx, profile, second, PathInGame, "second", out var hash, out var size);
        var commit = await tx.Commit();
        var winner = commit[current.Value];
        AssertWinner(commit.Db, profile, winner, commit[second.Value], hash, size);
        Assert.Equal((winner, winner, commit[old.Value], missingWins, !missingWins), Assert.Single(Conflicts(commit.Db, profile)));
        Assert.Equal((commit[ranked.Value], 1L, default(EntityId), default(EntityId), missingWins ? 0L : 1L, missingWins ? 1L : 0L),
            Assert.Single(Groups(commit.Db, profile)));
    }

    [Fact]
    public async Task LocalDeletionRetainsNullsInsteadOfBorrowingTheLosingFile()
    {
        var profile = await CreateLoadout();
        using var tx = Connection.BeginTransaction();
        var group = AddEmptyGroup(tx, profile, "mod");
        _ = new LoadoutItemGroupPriority.New(tx) { LoadoutId = profile, TargetId = group, Priority = ConflictPriority.From(99) };
        var mod = AddFile(tx, profile, group, PathInGame, "content", out var hash, out var size);
        _ = new LoadoutOverridesGroup.New(tx, out var local)
        {
            OverridesForId = profile,
            LoadoutItemGroup = new LoadoutItemGroup.New(tx, local)
            {
                IsGroup = true,
                LoadoutItem = new LoadoutItem.New(tx, local) { LoadoutId = profile, Name = "Local edits" },
            },
        };
        _ = new DeletedFile.New(tx, out var deletion)
        {
            Reason = "Removed locally",
            LoadoutItemWithTargetPath = new LoadoutItemWithTargetPath.New(tx, deletion)
            {
                TargetPath = PathInGame.ToGamePathParentTuple(profile.Id),
                LoadoutItem = new LoadoutItem.New(tx, deletion)
                {
                    LoadoutId = profile,
                    ParentId = local,
                    Name = PathInGame.FileName,
                },
            },
        };
        var commit = await tx.Commit();
        var db = commit.Db;
        var id = profile.LoadoutId;
        var deleted = commit[deletion];
        var leaf = Connection.Query<(EntityId, EntityId, bool, bool, bool)>(
            $"SELECT Id, Parent, IsDeleted, Hash IS NULL, Size IS NULL FROM synchronizer.WinningLeafLoadoutItem({db}) WHERE Loadout = {id}");
        Assert.Equal((deleted, commit[local], true, true, true), Assert.Single(leaf.ToArray()));
        var final = Connection.Query<(EntityId, LocationId, RelativePath, string, bool, bool)>(
            $"SELECT Id, Path.Location, Path.Path, ItemType::VARCHAR, Hash IS NULL, Size IS NULL FROM synchronizer.WinningFiles({db}) WHERE Loadout = {id}");
        Assert.Equal((deleted, PathInGame.LocationId, PathInGame.Path, "Deleted", true, true), Assert.Single(final.ToArray()));
        Assert.Equal((deleted, deleted, commit[mod.Value], true, false), Assert.Single(Conflicts(db, id)));
        PathPartPair[] empty = [];
        Assert.DoesNotContain(PathInGame, Synchronizer.BuildSyncTree(empty, empty, profile.Rebase()).Keys);
        await DisableItem(commit[local]);
        AssertWinner(Connection.Db, id, commit[mod.Value], commit[group.Value], hash, size);
        Assert.Empty(Conflicts(Connection.Db, id));
        Assert.Equal(hash, Synchronizer.BuildSyncTree(empty, empty, profile.Rebase())[PathInGame].Loadout.Hash);
    }
}
