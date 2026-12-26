using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewStoreGuardTests
{
    // Synthetic.Retired declares this Steam ID in PreviewActionFixture.
    private const string Reserved = "4123456791";

    [Theory]
    [InlineData(Reserved, true, true)]
    [InlineData(" 0" + Reserved + " ", true, true)]
    [InlineData(Reserved, false, false)]
    [InlineData("4123456792", true, false)]
    public async Task StoreProductIdIsScopedToTheStoreAndDistinctFromBuildIds(string product, bool steam, bool blocked)
    {
        await using var lab = new PreviewActionFixture();
        var original = lab.Game.LocatorResult;
        var store = steam ? GameStore.Steam : GameStore.GOG;
        var input = new GameLocatorResult
        {
            Game = original.Game,
            Locator = original.Locator,
            Path = original.Path,
            Store = store,
            StoreIdentifier = product,
            // A build or manifest can share the digits of an unrelated product.
            LocatorIds = [LocatorId.From(Reserved)],
        };
        var candidate = new GameInstallation(input, lab.Game.Locations);
        Assert.NotEqual(PreviewActionFixture.ProtectedGame, candidate.Game.GameId);
        Assert.NotEqual(PreviewActionFixture.ProtectedNexusId, candidate.Game.NexusModsGameId.Value);
        var before = lab.Connection.Db;
        Assert.Empty(GameInstallMetadata.All(before));
        if (blocked)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await lab.Manager.ManageInstallation(candidate);
            });
            Assert.Equal(before.BasisTxId, lab.Connection.Db.BasisTxId);
            Assert.Empty(GameInstallMetadata.All(lab.Connection.Db));
        }
        else
        {
            var registered = await lab.Manager.ManageInstallation(candidate);
            Assert.Equal(registered.Id, Assert.Single(GameInstallMetadata.All(lab.Connection.Db)).Id);
            Assert.Equal(candidate.Game.NexusModsGameId.Value, registered.GameId);
            Assert.Equal(store, registered.Store);
        }

        Assert.Empty(Loadout.All(lab.Connection.Db));
        Assert.Empty(lab.Collector.ReceivedCalls());
    }
}
