using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers.Rules;
using NexusMods.Backend;
using NexusMods.CrossPlatform;
using NexusMods.Games.Generic;
using NexusMods.Games.RedEngine;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Games.TestFramework;
using NexusMods.Hashing.xxHash3;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;

namespace NexusMods.DataModel.Tests;

public sealed class ApplyProtectionTests(ITestOutputHelper helper)
    : AIsolatedGameTest<ApplyProtectionTests, Cyberpunk2077Game>(helper)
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
    public async Task FailedReplacementPreservesEveryOriginal(bool missingContent)
    {
        Assert.IsType<UniversalStubbedGameLocator<Cyberpunk2077Game>>(GameInstallation.LocatorResult.Locator);
        var folder = GameInstallation.Locations[LocationId.Game].Path;
        Assert.Contains("NexusMods.Games.TestFramework-", folder.ToString());
        var original = folder.Combine("bin/original.txt");
        var sibling = folder.Combine("bin/sibling.txt");
        original.Parent.CreateDirectory();
        await original.WriteAllTextAsync("base game");
        await sibling.WriteAllTextAsync("another file");
        var profile = await CreateLoadout();
        await Synchronizer.Synchronize(profile);
        using (var tx = Connection.BeginTransaction())
        {
            await AddModAsync(tx, ["bin/sibling.txt", "bin/original.txt"], profile, "Replacement");
            await tx.Commit();
        }

        var current = profile.Rebase();
        var tree = await Synchronizer.BuildSyncTree(current);
        Synchronizer.ProcessSyncTree(tree);
        var key = new GamePath(LocationId.Game, "bin/original.txt");
        var node = tree[key];
        Assert.True(node.Actions.HasFlag(Actions.DeleteFromDisk | Actions.ExtractToDisk));
        if (missingContent)
            tree[key] = node with { Loadout = node.Loadout with { Hash = Hash.From(0xABCDEF1234) } };
        else
            await original.WriteAllTextAsync("user edit");

        var failure = await Record.ExceptionAsync(() => Synchronizer.RunActions(tree, current));
        Assert.NotNull(failure);
        Assert.True(original.FileExists);
        Assert.Equal(missingContent ? "base game" : "user edit", await original.ReadAllTextAsync());
        Assert.Equal("another file", await sibling.ReadAllTextAsync());
        Assert.DoesNotContain(original.Parent.EnumerateFiles(), file => file.FileName.ToString().StartsWith(".nma2-"));
    }
}
