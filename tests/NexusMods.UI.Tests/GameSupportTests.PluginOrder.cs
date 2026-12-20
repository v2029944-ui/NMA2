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
    private static IReviewedOrderService Reviews(IServiceProvider services) =>
        Assert.IsAssignableFrom<IReviewedOrderService>(services.GetRequiredService<ISynchronizerService>());

    [Fact]
    public async Task PluginReviewExplainsDependenciesPrioritiesAndCancellation()
    {
        await using var service = Open();
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        var plugins = game.Locations[LocationId.AppData].Path / "plugins.txt";
        plugins.Parent.CreateDirectory();
        const string original = "# user order\n*Patch.esp\n*External.esp\nDisabled.esp\n";
        await plugins.WriteAllTextAsync(original);
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        var patch = await Install(service, profile.LoadoutId, ("Patch.esp", Plugin(false, false, "Base.esm")));
        await Install(service, profile.LoadoutId, ("Base.esm", Plugin(false, true)));
        await Install(service, profile.LoadoutId, ("Z.esp", Plugin(false, false)));
        var db = service.GetRequiredService<IConnection>();
        var priority = LoadoutItemGroupPriority.FindByTarget(db.Db, patch.Id).Single();
        using (var tx = db.BeginTransaction())
        {
            tx.Add(priority.Id, LoadoutItemGroupPriority.Priority, ConflictPriority.From(900));
            await tx.Commit();
        }

        PluginOrderPreview? review = null;
        var applied = await Reviews(service).SynchronizeReviewedAsync(profile.LoadoutId, plan =>
        {
            review = plan;
            return Task.FromResult(false);
        });
        Assert.False(applied);
        Assert.NotNull(review);
        Assert.True(review.ChangesOrder);
        var rows = review.Positions.ToDictionary(entry => entry.Name);
        Assert.Equal(5, rows.Count);
        Assert.Equal(new PluginPosition("Patch.esp", 1, 4, false, 900, "Base.esm"), rows["Patch.esp"]);
        Assert.Equal(2, rows["Base.esm"].After);
        Assert.True(rows["Base.esm"].Master);
        Assert.Equal(3, rows["Z.esp"].After);
        Assert.Equal(new PluginPosition("External.esp", 2, 1, false, null, ""), rows["External.esp"]);
        Assert.Equal(new PluginPosition("Disabled.esp", 0, 0, false, null, ""), rows["Disabled.esp"]);
        Assert.Contains("Base.esm", PluginOrderDialog.Describe(rows["Patch.esp"]));
        Assert.Contains(UiText.GameReviewMaster, PluginOrderDialog.Describe(rows["Base.esm"]));
        Assert.Contains(UiText.ExternalOff, PluginOrderDialog.Describe(rows["Disabled.esp"]));
        Assert.Equal(original, await plugins.ReadAllTextAsync());
        Assert.False(game.Locations[LocationId.Game].Path.Combine("Data/Patch.esp").FileExists);
    }

    [Fact]
    public async Task PluginReviewAgreesWithDeploymentAndShowsDisabledManagedPlugin()
    {
        await using var service = Open();
        var game = Find<Fallout>(service);
        await Seed(game, "Fallout4.exe");
        var plugins = game.Locations[LocationId.AppData].Path / "plugins.txt";
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        var group = await Install(service, profile.LoadoutId, ("Active.esp", Plugin(true, false)));
        var sync = Reviews(service);
        PluginOrderPreview? approved = null;
        Assert.True(await sync.SynchronizeReviewedAsync(profile.LoadoutId, plan =>
        {
            approved = plan;
            return Task.FromResult(true);
        }));
        Assert.NotNull(approved);
        var first = Assert.Single(approved.Positions);
        Assert.Null(first.Before);
        Assert.Equal(1, first.After);
        Assert.Contains("*Active.esp", await plugins.ReadAllTextAsync());
        await Disable(service, group);
        PluginOrderPreview? removal = null;
        Assert.False(await sync.SynchronizeReviewedAsync(profile.LoadoutId, plan =>
        {
            removal = plan;
            return Task.FromResult(false);
        }));
        Assert.NotNull(removal);
        var last = Assert.Single(removal.Positions);
        Assert.Equal(1, last.Before);
        Assert.Null(last.After);
        Assert.Contains(UiText.GameReviewRemoved, PluginOrderDialog.Describe(last));
        Assert.Contains("*Active.esp", await plugins.ReadAllTextAsync());
    }

    [Fact]
    public async Task PluginReviewRejectsAnExternalEditEvenWhenTheRenderedOrderIsUnchanged()
    {
        await using var service = Open();
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        var plugins = game.Locations[LocationId.AppData].Path / "plugins.txt";
        plugins.Parent.CreateDirectory();
        await plugins.WriteAllTextAsync("*A.esp\n*B.esp\n");
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        await Install(service, profile.LoadoutId, ("A.esp", Plugin(false, false)), ("B.esp", Plugin(false, false)));
        const string external = "*B.esp\n*A.esp\n";
        await FluentActions.Awaiting(() => Reviews(service).SynchronizeReviewedAsync(profile.LoadoutId, async _ =>
        {
            await plugins.WriteAllTextAsync(external);
            return true;
        })).Should().ThrowAsync<IOException>();
        Assert.Equal(external, await plugins.ReadAllTextAsync());
        Assert.False(game.Locations[LocationId.Game].Path.Combine("Data/A.esp").FileExists);
        Assert.False(game.Locations[LocationId.Game].Path.Combine("Data/B.esp").FileExists);
    }

    [Fact]
    public async Task PluginReviewRejectsChangesBeforeDeactivatingAnExistingProfile()
    {
        await using var service = Open();
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        var manager = service.GetRequiredService<ILoadoutManager>();
        var first = await manager.CreateLoadout(game, "A");
        var next = await manager.CreateLoadout(game, "B");
        await Install(service, first.LoadoutId, ("Working.esp", Plugin(false, false)));
        await Install(service, next.LoadoutId, ("Replacement.esp", Plugin(false, false)));
        await game.GetGame().Synchronizer.Synchronize(first.Rebase());
        var plugins = game.Locations[LocationId.AppData].Path / "plugins.txt";
        const string external = "*Working.esp\n*New.esp\n";
        await FluentActions.Awaiting(() => Reviews(service).SynchronizeReviewedAsync(next.LoadoutId, async _ =>
        {
            await plugins.WriteAllTextAsync(external);
            return true;
        })).Should().ThrowAsync<IOException>();
        Assert.Equal(external, await plugins.ReadAllTextAsync());
        Assert.True(game.Locations[LocationId.Game].Path.Combine("Data/Working.esp").FileExists);
        Assert.False(game.Locations[LocationId.Game].Path.Combine("Data/Replacement.esp").FileExists);
    }

    [Fact]
    public async Task PluginReviewRejectsMissingAndCyclicMastersBeforeConfirmation()
    {
        await using var service = Open();
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        await Install(service, profile.LoadoutId, ("A.esp", Plugin(false, false, "B.esp")));
        var sync = Reviews(service);
        var calls = 0;
        Task<bool> Review(PluginOrderPreview plan)
        {
            calls++;
            return Task.FromResult(false);
        }
        await FluentActions.Awaiting(() => sync.SynchronizeReviewedAsync(profile.LoadoutId, Review))
            .Should().ThrowAsync<InvalidDataException>().WithMessage("*B.esp*");
        await Install(service, profile.LoadoutId, ("B.esp", Plugin(false, false, "A.esp")));
        await FluentActions.Awaiting(() => sync.SynchronizeReviewedAsync(profile.LoadoutId, Review))
            .Should().ThrowAsync<InvalidDataException>().WithMessage("*A.esp*");
        Assert.Equal(0, calls);
        Assert.False(game.Locations[LocationId.AppData].Path.Combine("plugins.txt").FileExists);
        Assert.False(game.Locations[LocationId.Game].Path.Combine("Data/A.esp").FileExists);
    }
}
