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
    [InlineData(false)]
    [InlineData(true)]
    public async Task DamagedExternalHeaderCannotAuthorizeWritingEitherOrder(bool fallout)
    {
        await using var service = Open();
        var game = fallout ? Find<Fallout>(service) : Find<Skyrim>(service);
        await Seed(game, fallout ? "Fallout4.exe" : "SkyrimSE.exe");
        var external = await Seed(game, "Data/External.esp");
        var data = Plugin(fallout, false, "Base.esp");
        data[0] = 0;
        await external.WriteAllBytesAsync(data);
        var plugins = game.Locations[LocationId.AppData].Path / "plugins.txt";
        plugins.Parent.CreateDirectory();
        const string original = "*External.esp\n";
        await plugins.WriteAllTextAsync(original);
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        await Install(service, profile.LoadoutId, ("Base.esp", Plugin(fallout, false)));
        PluginOrderPreview? captured = null;

        await FluentActions.Awaiting(() => Reviews(service).SynchronizeReviewedAsync(profile.LoadoutId, order =>
        {
            captured = order;
            return Task.FromResult(true);
        })).Should().ThrowAsync<InvalidDataException>();
        Assert.NotNull(captured);
        var blocked = Assert.Single(captured.Positions, row => row.BlocksDeployment);
        Assert.Equal("External.esp", blocked.Name);
        Assert.False(blocked.ExternalHeaderRead);
        Assert.Contains(UiMessage.Format(UiText.GameReviewBlocked, blocked.Name), PluginOrderDialog.Describe(blocked));
        await FluentActions.Awaiting(() => game.GetGame().Synchronizer.Synchronize(profile.Rebase()))
            .Should().ThrowAsync<InvalidDataException>();
        Assert.Equal(original, await plugins.ReadAllTextAsync());
        Assert.Equal(data, await external.ReadAllBytesAsync());
        Assert.False(game.Locations[LocationId.Game].Path.Combine("Data/Base.esp").FileExists);
    }
}
