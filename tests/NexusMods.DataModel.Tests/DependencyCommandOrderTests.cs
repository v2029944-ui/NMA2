using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Backend;
using NexusMods.CrossPlatform;
using NexusMods.Games.Generic;
using NexusMods.Games.RedEngine;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Games.TestFramework;
using NexusMods.HyperDuck;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;

namespace NexusMods.DataModel.Tests;

public sealed class DependencyCommandOrderTests(ITestOutputHelper helper)
    : AIsolatedGameTest<DependencyCommandOrderTests, Cyberpunk2077Game>(helper)
{
    protected override IServiceCollection AddServices(IServiceCollection services)
        => base.AddServices(services)
            .AddOSInterop()
            .AddRuntimeDependencies()
            .AddGenericGameSupport()
            .AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.61"), stores: [GameStore.ManuallyAdded])
            .AddRedEngineGames();

    [Theory]
    [InlineData("win A", "BCA")]
    [InlineData("lose C", "CAB")]
    [InlineData("remove C", "AB")]
    public async Task EditingTiedGroupsPreservesTheRelativeOrderOfOtherTargets(string command, string expected)
    {
        var profile = await CreateLoadout();
        var id = profile.LoadoutId;
        using var tx = Connection.BeginTransaction();
        var groups = "ABC".ToDictionary(name => name, name => AddEmptyGroup(tx, id, name.ToString()));
        var priorities = "BAC".ToDictionary(name => name, name => new LoadoutItemGroupPriority.New(tx)
        {
            LoadoutId = id,
            TargetId = groups[name],
            Priority = ConflictPriority.From(10),
        });
        var path = new GamePath(LocationId.Game, "mod/rank.dat");
        var files = "ABC".ToDictionary(name => name, name => AddFile(tx, id, groups[name], path, name.ToString(), out _, out _));
        var commit = await tx.Commit();

        EntityId Group(char key) => commit[groups[key].Value];
        LoadoutItemGroupPriorityId Priority(char key) => LoadoutItemGroupPriorityId.From(commit[priorities[key].Id]);

        void AssertOrder(string order)
        {
            var db = Connection.Db;
            var targets = Connection.Query<EntityId>(
                $"SELECT Target FROM synchronizer.PriorityGroups({db}) WHERE Loadout = {id} ORDER BY Index").ToArray();
            Assert.Equal(order.Select(Group).ToArray(), targets);
            var winning = Connection.Query<EntityId>(
                $"SELECT Id FROM synchronizer.WinningFiles({db}) WHERE Loadout = {id}").ToArray();
            Assert.Equal(commit[files[order[^1]].Value], Assert.Single(winning));
        }

        AssertOrder("ABC");
        switch (command)
        {
            case "win A":
                await LoadoutManager.WinAllFileConflicts([Priority('A')]);
                break;
            case "lose C":
                await LoadoutManager.LoseAllFileConflicts([Priority('C')]);
                break;
            case "remove C":
                await LoadoutManager.RemoveItems([LoadoutItemGroupId.From(Group('C'))]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(command));
        }

        AssertOrder(expected);
        var values = LoadoutItemGroupPriority.FindByLoadout(Connection.Db, id).Select(p => p.Priority.Value).Order().ToArray();
        Assert.Equal(Enumerable.Range(1, expected.Length).Select(i => (ulong)i).ToArray(), values);
    }
}
