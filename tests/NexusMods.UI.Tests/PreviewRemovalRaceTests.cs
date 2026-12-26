using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewRemovalRaceTests
{
    [Theory]
    [InlineData("reparent")]
    [InlineData("new-profile")]
    [InlineData("cancel")]
    public async Task AStagedRemovalRechecksEveryGroupAtCommit(string change)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var target = await manager.CreateLoadout(NmaFixture.Game(services), "target");
        var other = await manager.CreateLoadout(NmaFixture.Game(services), "second");
        var (file, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var requested = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var root = await InstallCollectionJob.Create(services, target.LoadoutId, file, revision, requested);
        var basis = connection.Db;
        var member = NexusCollectionItemLoadoutGroup.All(basis).First().Id;
        Assert.Equal(root.Id, LoadoutItem.Load(basis, member).ParentId.Value);
        var store = services.GetRequiredService<IFileStore>();
        var hash = file.AsLibraryFile().Hash;
        var original = Path.Combine(fixture.Root.FullName, "bundle.zip");
        var path = services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(original);
        await store.BackupFiles([new ArchivedFileEntry(new NativeFileStreamFactory(path), hash, file.AsLibraryFile().Size)], deduplicate: true);
        var bytes = await store.Load(hash, default);
        Assert.Equal(await File.ReadAllBytesAsync(original), bytes);
        Assert.NotEmpty(bytes);
        using var cancel = new CancellationTokenSource();
        using var tx = connection.BeginTransaction();
        CollectionRemoval.Stage(tx, basis, revision.Id, RemovalScope.InstalledRevision, cancel.Token);
        EntityId? otherParent = null;
        switch (change)
        {
            case "reparent":
                otherParent = LoadoutItem.FindByLoadout(basis, other.Id)
                    .First(item => LoadoutItemGroup.Load(basis, item.Id).IsValid()).Id;
                using (var move = connection.BeginTransaction())
                {
                    move.Add(member, LoadoutItem.Parent, otherParent.Value);
                    move.Add(member, LoadoutItem.Loadout, other.Id);
                    await move.Commit();
                }
                break;
            case "new-profile":
                var added = await InstallCollectionJob.Create(services, other.LoadoutId, file, revision, requested);
                Assert.NotEqual(root.Id, added.Id);
                Assert.True(CollectionDownloader.IsFullyInstalled(requested, added.AsCollectionGroup(), connection.Db));
                break;
            case "cancel":
                cancel.Cancel();
                break;
        }

        var winner = connection.Db;
        var firstItems = LoadoutItem.FindByLoadout(winner, target.Id).Select(item => item.Id).OrderBy(id => id.Value).ToArray();
        var secondItems = LoadoutItem.FindByLoadout(winner, other.Id).Select(item => item.Id).OrderBy(id => id.Value).ToArray();
        var error = await Record.ExceptionAsync(async () => await tx.Commit());
        Assert.NotNull(error);
        if (change == "cancel")
            Assert.IsAssignableFrom<OperationCanceledException>(error.GetBaseException());
        else
            Assert.Equal(change == "new-profile" ? UiText.VChanged : UiText.GameChangesUnavailable,
                Assert.IsType<InvalidOperationException>(error.GetBaseException()).Message);

        var after = connection.Db;
        Assert.Equal(winner.BasisTxId, after.BasisTxId);
        Assert.Equal(firstItems, LoadoutItem.FindByLoadout(after, target.Id).Select(item => item.Id).OrderBy(id => id.Value));
        Assert.Equal(secondItems, LoadoutItem.FindByLoadout(after, other.Id).Select(item => item.Id).OrderBy(id => id.Value));
        Assert.Equal(otherParent ?? root.Id, LoadoutItem.Load(after, member).ParentId.Value);
        Assert.Equal(change == "reparent" ? other.LoadoutId : target.LoadoutId, LoadoutItem.Load(after, member).LoadoutId);
        Assert.True(CollectionRevisionMetadata.Load(after, revision.Id).IsValid());
        Assert.All(requested, item => Assert.True(CollectionDownload.Load(after, item.Id).IsValid()));
        Assert.Equal(change == "new-profile" ? 2 : 1, after.Datoms(NexusCollectionLoadoutGroup.LibraryFile, file.Id).Count);
        Assert.Equal(bytes, await store.Load(hash, default));
        Assert.Equal(await File.ReadAllBytesAsync(original), bytes);
    }

    [Fact]
    public async Task ASharedRevisionAndItsMembersDisappearTogetherBeforeReleasingTheSource()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var downloader = services.GetRequiredService<CollectionDownloader>();
        var first = await manager.CreateLoadout(NmaFixture.Game(services), "first");
        var second = await manager.CreateLoadout(NmaFixture.Game(services), "second");
        var (file, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var requests = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var a = await InstallCollectionJob.Create(services, first.LoadoutId, file, revision, requests);
        var b = await InstallCollectionJob.Create(services, second.LoadoutId, file, revision, requests);
        var library = services.GetRequiredService<ILibraryService>();
        var before = connection.Db;
        Assert.True(CollectionDownloader.IsFullyInstalled(requests, a.AsCollectionGroup(), before));
        Assert.True(CollectionDownloader.IsFullyInstalled(requests, b.AsCollectionGroup(), before));
        var members = NexusCollectionItemLoadoutGroup.All(before).Select(item => item.Id).ToArray();
        Assert.Equal(2 * requests.Length, members.Length);
        var selected = LibraryItem.Load(before, file.Id);
        var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            library.RemoveLibraryItems([selected], GarbageCollectorRunMode.DoNotRun));
        Assert.Equal(UiText.GameChangesUnavailable, blocked.Message);
        Assert.Equal(before.BasisTxId, connection.Db.BasisTxId);

        await downloader.DeleteInstalledRevisionAsync(revision, default);
        var removed = connection.Db;
        Assert.True(removed.BasisTxId.Value > before.BasisTxId.Value);
        Assert.False(CollectionRevisionMetadata.Load(removed, revision.Id).IsValid());
        for (var t = before.BasisTxId.Value; t <= removed.BasisTxId.Value; t++)
        {
            var snapshot = connection.AsOf(TxId.From(t));
            var live = CollectionRevisionMetadata.Load(snapshot, revision.Id).IsValid();
            Assert.Equal(live, LoadoutItem.Load(snapshot, a.Id).IsValid());
            Assert.Equal(live, LoadoutItem.Load(snapshot, b.Id).IsValid());
            Assert.All(members, id => Assert.Equal(live, LoadoutItem.Load(snapshot, id).IsValid()));
            Assert.All(requests, item => Assert.Equal(live, CollectionDownload.Load(snapshot, item.Id).IsValid()));
            Assert.True(LibraryItem.Load(snapshot, file.Id).IsValid());
        }
        Assert.All(members, id => Assert.Empty(LoadoutItemGroupPriority.FindByTarget(removed, id)));
        Assert.Empty(removed.Datoms(NexusCollectionLoadoutGroup.LibraryFile, file.Id));
        Assert.Empty(removed.Datoms(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, file.Id));
        Assert.True(Loadout.Load(removed, first.Id).IsValid());
        Assert.True(Loadout.Load(removed, second.Id).IsValid());
        await library.RemoveLibraryItems([LibraryItem.Load(removed, file.Id)], GarbageCollectorRunMode.DoNotRun);
        Assert.False(LibraryItem.Load(connection.Db, file.Id).IsValid());
    }
}
