using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.GC;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewArchiveGuardTests
{
    private static async Task Assign(IConnection connection, GameId owner, params LocalFile.ReadOnly[] files)
    {
        using var tx = connection.BeginTransaction();
        foreach (var file in files) tx.Add(file.Id, LocalFile.TargetGame, owner);
        await tx.Commit();
    }

    [Theory]
    [InlineData("Pin")]
    [InlineData("Library")]
    [InlineData("RemoveOld")]
    [InlineData("Confirmed")]
    public async Task ArchiveCommandsRecheckOwnershipAndRejectWholeMixedSelection(string command)
    {
        await using var lab = new PreviewActionFixture();
        var db = lab.Connection;
        var catalog = VersionCatalog.For(lab.Services);
        var control = await lab.Archive("Control");
        var controlNext = await lab.Archive("Control", "2.0");
        var ordinary = await lab.Archive("Ordinary");
        var ordinaryNext = await lab.Archive("Ordinary", "2.0");
        var former = await lab.Archive("Former");
        var formerNext = await lab.Archive("Former", "2.0");
        await Assign(db, lab.Game.Game.GameId, control, controlNext, ordinary, ordinaryNext, former, formerNext);
        var rows = await catalog.ReadAsync(null, default);
        ModChoice Choice(LocalFile.ReadOnly file) => Assert.Single(rows, row => row.File.Id.Value == file.Id);
        var accepted = Choice(control);
        var first = Choice(ordinary);
        var protectedRow = Choice(former);
        Assert.True(accepted.CanClean);
        Assert.True(first.CanClean);
        Assert.True(protectedRow.CanClean);

        async Task Execute(params ModChoice[] selection)
        {
            switch (command)
            {
                case "Pin":
                    await catalog.PinAsync(selection[^1].File, true);
                    break;
                case "Library":
                    await lab.Library.RemoveLibraryItems(selection.Select(row => LibraryItem.Load(db.Db, row.File.Id)),
                        GarbageCollectorRunMode.DoNotRun);
                    break;
                case "RemoveOld":
                    await catalog.RemoveOldAsync(selection, default);
                    break;
                case "Confirmed":
                    await catalog.CleanConfirmedAsync(selection, null, default);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(command));
            }
        }

        await Execute(accepted);
        if (command == "Pin")
            Assert.True(UpdateRecords.Read<FileRule>(db.Db, UpdateRecords.FileKey(accepted.File.Id))?.Pinned);
        else
            Assert.False(LibraryItem.Load(db.Db, control.Id).IsValid());
        await Assign(db, PreviewActionFixture.ProtectedGame, former, formerNext);
        var before = db.Db;
        var store = lab.Services.GetRequiredService<IFileStore>();
        var hash = Assert.Single(LibraryArchive.Load(before, former.Id).Children).AsLibraryFile().Hash;
        var contents = await store.Load(hash, token: default);
        lab.Collector.ClearReceivedCalls();

        // Both arguments still describe ordinary items. The current owner in the database wins.
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Execute(first, protectedRow));
        Assert.Equal(before.BasisTxId, db.Db.BasisTxId);
        Assert.True(LibraryItem.Load(db.Db, ordinary.Id).IsValid());
        Assert.True(LibraryItem.Load(db.Db, former.Id).IsValid());
        Assert.True(LibraryItem.Load(db.Db, formerNext.Id).IsValid());
        Assert.Null(UpdateRecords.Read<FileRule>(db.Db, UpdateRecords.FileKey(protectedRow.File.Id)));
        Assert.Equal(contents, await store.Load(hash, token: default));
        Assert.Empty(lab.Collector.ReceivedCalls());
    }

    [Fact]
    public async Task NoExpiredEntriesNeverStartCleanupOrWrite()
    {
        await using var lab = new PreviewActionFixture();
        var catalog = VersionCatalog.For(lab.Services);
        var before = lab.Connection.Db;
        lab.Collector.ClearReceivedCalls();
        Assert.Equal(0, await catalog.PurgeExpiredAsync(DateTimeOffset.UtcNow, default));
        Assert.Equal(before.BasisTxId, lab.Connection.Db.BasisTxId);
        Assert.Empty(lab.Collector.ReceivedCalls());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ExpirationChecksReservedOwnerBeforeDeletion(bool protect, bool keepCurrentOwnerAttribute)
    {
        await using var lab = new PreviewActionFixture();
        var db = lab.Connection;
        var catalog = VersionCatalog.For(lab.Services);
        var file = await lab.Archive("Reserve");
        var game = protect ? PreviewActionFixture.ProtectedGame : lab.Game.Game.GameId;
        await Assign(db, game, file);
        var original = db.Db;
        var id = LibraryItem.Load(original, file.Id).LibraryItemId;
        var key = UpdateRecords.ReserveKey(id);
        var record = new StoredVersion(file.Id.Value, original.BasisTxId.Value, DateTimeOffset.UnixEpoch, null);
        using (var tx = db.BeginTransaction())
        {
            tx.Retract(file.Id, LocalFile.OriginalPath, file.OriginalPath);
            if (!keepCurrentOwnerAttribute) tx.Retract(file.Id, LocalFile.TargetGame, game);
            UpdateRecords.Save(tx, original, key, record);
            await tx.Commit();
        }

        var before = db.Db;
        Assert.False(LocalFile.Load(before, file.Id).IsValid());
        Assert.True(LibraryFile.Load(before, file.Id).IsValid());
        Assert.Equal(record, UpdateRecords.Read<StoredVersion>(before, key));
        var store = lab.Services.GetRequiredService<IFileStore>();
        var hash = Assert.Single(LibraryArchive.Load(before, file.Id).Children).AsLibraryFile().Hash;
        var contents = await store.Load(hash, token: default);
        lab.Collector.ClearReceivedCalls();

        var removed = await catalog.PurgeExpiredAsync(DateTimeOffset.UnixEpoch.AddDays(1), default);
        if (protect)
        {
            Assert.Equal(0, removed);
            Assert.Equal(before.BasisTxId, db.Db.BasisTxId);
            Assert.Equal(record, UpdateRecords.Read<StoredVersion>(db.Db, key));
            Assert.True(LibraryFile.Load(db.Db, file.Id).IsValid());
            Assert.Equal(contents, await store.Load(hash, token: default));
            Assert.Empty(lab.Collector.ReceivedCalls());
        }
        else
        {
            Assert.Equal(1, removed);
            Assert.Null(UpdateRecords.Read<StoredVersion>(db.Db, key));
            Assert.False(LibraryFile.Load(db.Db, file.Id).IsValid());
            await lab.Collector.Received(1).RunAsync();
        }
    }
}
