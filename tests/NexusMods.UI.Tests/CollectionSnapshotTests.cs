using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

public sealed class CollectionSnapshotTests
{
    [Fact]
    public async Task ACopyFinishesItsOwnPendingRulesWithoutCompletingTheSource()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var database = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var original = await manager.CreateLoadout(NmaFixture.Game(services), "Оригинал");
        var (file, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var mods = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var group = await InstallCollectionJob.Create(services, original.LoadoutId, file, revision, mods);
        using (var tx = database.BeginTransaction())
        {
            tx.Add(group.Id, NexusCollectionLoadoutGroup.SetupPending, Null.Instance);
            tx.Add(group.Id, LoadoutItem.Disabled, Null.Instance);
            await tx.Commit();
        }

        var copy = await manager.CopyLoadout(original.LoadoutId, suggestedName: "Копия");
        var pending = CollectionDownloader.GetCollectionGroup(revision, copy.LoadoutId, database.Db).Value;
        Assert.NotEqual(group.Id, pending.Id);
        Assert.True(pending.IsSetupPending);
        Assert.True(LoadoutItem.Load(database.Db, pending.Id).IsDisabled);
        Assert.Equal(mods.Length, pending.GetCollectionItems().Count());
        var complete = await InstallCollectionJob.Create(services, copy.LoadoutId, file, revision, mods);
        Assert.Equal(pending.Id, complete.Id);
        Assert.False(complete.IsSetupPending);
        Assert.False(UpdateDocument.Load(database.Db, complete.Id).IsValid());
        Assert.True(CollectionDownloader.IsFullyInstalled(mods, complete.AsCollectionGroup(), database.Db));
        Assert.False(LoadoutItem.Load(database.Db, complete.Id).IsDisabled);
        var previous = group.Rebase(database.Db);
        Assert.True(previous.IsSetupPending);
        Assert.True(LoadoutItem.Load(database.Db, group.Id).IsDisabled);
        Assert.False(CollectionDownloader.IsFullyInstalled(mods, previous.AsCollectionGroup(), database.Db));
        Assert.Equal(2 * mods.Length, NexusCollectionItemLoadoutGroup.All(database.Db).Count());
    }

    [Fact]
    public async Task AQueuedRowCannotRecreateADeletedCollection()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var database = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Отмена установки");
        var (file, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var mods = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, mods);
        var job = await InstallCollectionDownloadJob.Create(services, profile.LoadoutId, mods[0], default);
        var downloader = services.GetRequiredService<CollectionDownloader>();
        await downloader.DeleteCollectionLoadoutGroup(revision, default);
        Assert.Empty(NexusCollectionLoadoutGroup.All(database.Db));
        var monitor = services.GetRequiredService<IJobMonitor>();
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await monitor.Begin<InstallCollectionDownloadJob, LoadoutItemGroup.ReadOnly>(job);
        });
        Assert.Empty(NexusCollectionLoadoutGroup.All(database.Db));
        Assert.Empty(NexusCollectionItemLoadoutGroup.All(database.Db));
    }
}
