using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Collections;
using NexusMods.DataModel.Undo;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class DescriptorRestoreTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UndoMustNotReviveAReferenceAfterLibraryRemoval(bool withMembers)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var conn = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Target");
        var (descriptor, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        await InstallCollectionJob.Create(services, profile.LoadoutId, descriptor, revision, withMembers ? required : []);
        Assert.Single(conn.Db.Datoms(NexusCollectionLoadoutGroup.LibraryFile, descriptor.Id));
        Assert.Equal(withMembers ? required.Length : 0,
            conn.Db.Datoms(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, descriptor.Id).Count());
        var undo = new UndoService(conn);
        using var snapshot = conn.BeginTransaction();
        snapshot.Add(EntityId.From(TxId.Tmp.Value), LoadoutSnapshot.Snapshot, profile.Id);
        await snapshot.Commit();
        var key = EntityId.From(conn.Db.BasisTxId.Value);
        var restore = Assert.Single(undo.RevisionsFor(profile.Id), item => item.Revision.TxEntity == key).Revision;

        await services.GetRequiredService<CollectionDownloader>().DeleteCollectionLoadoutGroup(revision, default);
        var library = services.GetRequiredService<ILibraryService>();
        var file = LibraryItem.Load(conn.Db, descriptor.Id);
        Assert.True(file.IsValid());
        await library.RemoveLibraryItems([file], GarbageCollectorRunMode.DoNotRun);
        var before = conn.Db;
        Assert.False(LibraryItem.Load(before, descriptor.Id).IsValid());
        Assert.Empty(before.Datoms(NexusCollectionLoadoutGroup.LibraryFile, descriptor.Id));
        Assert.Empty(before.Datoms(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, descriptor.Id));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => undo.RevertTo(restore));
        Assert.Equal("The revision references a missing library item.", error.Message);
        Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
        Assert.False(LibraryItem.Load(conn.Db, descriptor.Id).IsValid());
        Assert.Empty(conn.Db.Datoms(NexusCollectionLoadoutGroup.LibraryFile, descriptor.Id));
        Assert.Empty(conn.Db.Datoms(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, descriptor.Id));
    }
}
