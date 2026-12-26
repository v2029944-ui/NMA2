using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewCollectionRemovalTests
{
    [Theory]
    [InlineData("groups")]
    [InlineData("revision")]
    [InlineData("collection")]
    [InlineData("descendant")]
    public async Task SharedCollectionCannotBeRemovedThroughAnOrdinaryProfile(string command)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var downloader = services.GetRequiredService<CollectionDownloader>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "regular");
        var (file, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var original = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, required);
        var copy = await manager.CopyLoadout(profile.LoadoutId, suggestedName: "retired");
        var groups = NexusCollectionLoadoutGroup.All(connection.Db).ToArray();
        Assert.Equal(2, groups.Length);
        var protectedGroup = Assert.Single(groups, group => group.Id != original.Id);
        var collection = revision.Collection;
        using (var tx = connection.BeginTransaction())
        {
            var retired = new GameInstallMetadata.New(tx)
            {
                Store = GameStore.ManuallyAdded,
                Name = "not managed",
                Path = Path.Join(fixture.Root.FullName, "inactive"),
                GameId = PreviewActionFixture.ProtectedNexusId,
            };
            tx.Add(copy.LoadoutId, Loadout.Installation, retired.Id);
            if (command == "descendant")
            {
                tx.Add(protectedGroup.Id, LoadoutItem.Loadout, profile.LoadoutId);
                Assert.NotEmpty(protectedGroup.AsCollectionGroup().AsLoadoutItemGroup().Children);
            }
            await tx.Commit();
        }

        var before = connection.Db;
        Assert.Equal(PreviewActionFixture.ProtectedNexusId, Loadout.Load(before, copy.Id).Installation.GameId);
        var regularItems = LoadoutItem.FindByLoadout(before, profile.Id).Select(x => x.Id).OrderBy(id => id.Value).ToArray();
        var retiredItems = LoadoutItem.FindByLoadout(before, copy.Id).Select(x => x.Id).OrderBy(id => id.Value).ToArray();
        Assert.NotEmpty(retiredItems);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            switch (command)
            {
                case "revision":
                    await downloader.DeleteRevision(revision);
                    break;
                case "collection":
                    await downloader.DeleteCollection(collection);
                    break;
                default:
                    await downloader.DeleteCollectionLoadoutGroup(revision, default);
                    break;
            }
        });
        Assert.Equal(UiText.GameChangesUnavailable, error.Message);
        var after = connection.Db;
        Assert.Equal(before.BasisTxId, after.BasisTxId);
        Assert.Equal(regularItems, LoadoutItem.FindByLoadout(after, profile.Id).Select(x => x.Id).OrderBy(id => id.Value));
        Assert.Equal(retiredItems, LoadoutItem.FindByLoadout(after, copy.Id).Select(x => x.Id).OrderBy(id => id.Value));
        Assert.True(CollectionMetadata.Load(after, collection.Id).IsValid());
        Assert.True(CollectionRevisionMetadata.Load(after, revision.Id).IsValid());
        Assert.Equal(2, NexusCollectionLoadoutGroup.All(after).Count());
        Assert.All(required, item => Assert.True(CollectionDownload.Load(after, item.Id).IsValid()));
    }

    [Fact]
    public async Task OrdinaryUninstalledCollectionStillSupportsBothMetadataCleanupCommands()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var downloader = services.GetRequiredService<CollectionDownloader>();
        var (_, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var collection = revision.Collection;
        var items = revision.Downloads.Select(d => d.Id).ToArray();
        Assert.NotEmpty(items);
        await downloader.DeleteRevision(revision);
        Assert.False(CollectionRevisionMetadata.Load(connection.Db, revision.Id).IsValid());
        Assert.All(items, id => Assert.False(CollectionDownload.Load(connection.Db, id).IsValid()));
        Assert.True(CollectionMetadata.Load(connection.Db, collection.Id).IsValid());
        await downloader.DeleteCollection(collection);
        Assert.False(CollectionMetadata.Load(connection.Db, collection.Id).IsValid());
    }
}
