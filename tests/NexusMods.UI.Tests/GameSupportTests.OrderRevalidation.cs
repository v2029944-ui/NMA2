using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Localization;
using Fallout = NexusMods.Games.CreationEngine.Fallout4.Fallout4;
using Skyrim = NexusMods.Games.CreationEngine.SkyrimSE.SkyrimSE;

namespace NexusMods.UI.Tests;

public sealed partial class GameSupportTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExternalPluginDependingOnALaterManagedPluginBlocksDeployment(bool fallout)
    {
        await using var service = Open();
        var game = fallout ? Find<Fallout>(service) : Find<Skyrim>(service);
        await Seed(game, fallout ? "Fallout4.exe" : "SkyrimSE.exe");
        var external = await Seed(game, "Data/Ext.esp");
        var original = Plugin(fallout, false, "Base.esp");
        await external.WriteAllBytesAsync(original);
        var plugins = game.Locations[LocationId.AppData].Path / "plugins.txt";
        plugins.Parent.CreateDirectory();
        const string text = "*Ext.esp\n";
        await plugins.WriteAllTextAsync(text);
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        await Install(service, profile.LoadoutId, ("Base.esp", Plugin(fallout, false)));
        var calls = 0;
        var attempt = await FluentActions.Awaiting(() => Reviews(service).SynchronizeReviewedAsync(profile.LoadoutId, _ =>
        {
            calls++;
            return Task.FromResult(false);
        })).Should().ThrowAsync<InvalidDataException>();
        Assert.Contains("Ext.esp", attempt.Which.Message);
        Assert.Contains("Base.esp", attempt.Which.Message);
        Assert.Equal(0, calls);

        await FluentActions.Awaiting(() => game.GetGame().Synchronizer.Synchronize(profile.Rebase()))
            .Should().ThrowAsync<InvalidDataException>();
        Assert.Equal(text, await plugins.ReadAllTextAsync());
        Assert.Equal(original, await external.ReadAllBytesAsync());
        Assert.False(game.Locations[LocationId.Game].Path.Combine("Data/Base.esp").FileExists);
    }

    [Fact]
    public async Task PluginReviewDistinguishesImplicitMastersAndUnreadableExternalHeaders()
    {
        await using var service = Open();
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        await Seed(game, "Data/Skyrim.esm");
        await Seed(game, "Data/Manual.esp");
        var valid = await Seed(game, "Data/Valid.esp");
        await valid.WriteAllBytesAsync(Plugin(false, false, "Skyrim.esm"));
        var plugins = game.Locations[LocationId.AppData].Path / "plugins.txt";
        plugins.Parent.CreateDirectory();
        const string text = "*Skyrim.esm\n*Manual.esp\n*Valid.esp\n";
        await plugins.WriteAllTextAsync(text);
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        await Install(service, profile.LoadoutId, ("Patch.esp", Plugin(false, false)));

        PluginOrderPreview? review = null;
        Assert.False(await Reviews(service).SynchronizeReviewedAsync(profile.LoadoutId, plan =>
        {
            review = plan;
            return Task.FromResult(false);
        }));
        Assert.NotNull(review);
        var rows = review.Positions.ToDictionary(row => row.Name);
        Assert.True(rows["Skyrim.esm"].Implicit);
        var description = PluginOrderDialog.Describe(rows["Skyrim.esm"]);
        Assert.Contains(UiText.GameReviewImplicit, description);
        Assert.DoesNotContain(UiText.GameReviewRemoved, description);
        Assert.False(rows["Manual.esp"].ExternalHeaderRead);
        Assert.Contains(UiText.GameReviewUnreadable, PluginOrderDialog.Describe(rows["Manual.esp"]));
        Assert.True(rows["Valid.esp"].ExternalHeaderRead);
        Assert.Equal("Skyrim.esm", rows["Valid.esp"].Dependencies);
        Assert.Equal(text, await plugins.ReadAllTextAsync());
    }

    [Fact]
    public async Task PriorityTieRequiresSynchronizationEvenIfSortedTargetsStayInPlace()
    {
        await using var service = Open();
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        var a = await Install(service, profile.LoadoutId, ("Z.esp", Plugin(false, false)));
        var b = await Install(service, profile.LoadoutId, ("A.esp", Plugin(false, false)));
        var db = service.GetRequiredService<IConnection>();
        var priorities = new[] { a, b }.Select(group => LoadoutItemGroupPriority.FindByTarget(db.Db, group.Id).Single())
            .OrderBy(p => p.TargetId.Value).ToArray();
        using (var tx = db.BeginTransaction())
        {
            tx.Add(priorities[0].Id, LoadoutItemGroupPriority.Priority, ConflictPriority.From(10));
            tx.Add(priorities[1].Id, LoadoutItemGroupPriority.Priority, ConflictPriority.From(20));
            await tx.Commit();
        }
        var sync = game.GetGame().Synchronizer;
        await sync.Synchronize(profile.Rebase());
        var applied = profile.Rebase();
        Assert.False(sync.ShouldSynchronize(applied, sync.GetPreviouslyAppliedDiskState(applied.Installation),
            sync.GetDiskStateForGame(applied.Installation)));
        using (var tx = db.BeginTransaction())
        {
            tx.Add(priorities[1].Id, LoadoutItemGroupPriority.Priority, ConflictPriority.From(10));
            await tx.Commit();
        }
        var changed = profile.Rebase();
        Assert.True(sync.ShouldSynchronize(changed, sync.GetPreviouslyAppliedDiskState(changed.Installation),
            sync.GetDiskStateForGame(changed.Installation)));
    }
}
