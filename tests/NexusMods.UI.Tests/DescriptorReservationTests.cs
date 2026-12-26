using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Collections;
using NexusMods.DataModel.Undo;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.IndexSegments;
using NexusMods.MnemonicDB.Abstractions.Query;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class DescriptorReservationTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RestoringOneDescriptorLinkRespectsReservations(bool member, bool reserved)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var conn = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Synthetic");
        var (file, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var parent = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, member ? required : []);
        var members = conn.Db.Datoms(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, file.Id)
            .Select(row => row.E).OrderBy(id => id.Value).ToArray();
        Assert.Equal(member ? required.Length : 0, members.Length);
        if (member) Assert.NotEmpty(members);
        var target = member ? members[0] : parent.Id;
        var field = member ? NexusCollectionBundledLoadoutGroup.CollectionLibraryFile : NexusCollectionLoadoutGroup.LibraryFile;
        var undo = new UndoService(conn);
        using var snapshot = conn.BeginTransaction();
        snapshot.Add(EntityId.From(TxId.Tmp.Value), LoadoutSnapshot.Snapshot, profile.Id);
        await snapshot.Commit();
        var desired = conn.Db;
        var marker = EntityId.From(desired.BasisTxId.Value);
        var restore = Assert.Single(undo.RevisionsFor(profile.Id), row => row.Revision.TxEntity == marker).Revision;
        Assert.True(field.TryGetValue(LoadoutItem.Load(desired, target), out var previous));
        Assert.Equal(file.Id, previous);

        // Remove a single edge. All descendants and their owner remain valid.
        using var detach = conn.BeginTransaction();
        detach.Retract(target, field, file.Id);
        await detach.Commit();
        var key = UpdateRecords.ReserveKey(LibraryItemId.From(file.Id));
        Assert.Null(UpdateRecords.Read<StoredVersion>(conn.Db, key));
        var backup = new StoredVersion(file.Id.Value, conn.Db.BasisTxId.Value, DateTimeOffset.MaxValue, null);
        if (reserved)
        {
            using var reserve = conn.BeginTransaction();
            UpdateRecords.Save(reserve, conn.Db, key, backup);
            await reserve.Commit();
            Assert.Equal(backup, UpdateRecords.Read<StoredVersion>(conn.Db, key));
        }

        var before = conn.Db;
        var item = LoadoutItem.Load(before, target);
        Assert.Equal(profile.LoadoutId, item.LoadoutId);
        Assert.False(field.TryGetValue(item, out _));
        Assert.True(LibraryItem.Load(before, file.Id).IsValid());
        var history = undo.RevisionsFor(profile.Id).Select(r => r.Revision).OrderBy(r => r.TxEntity.Value).ToArray();
        if (reserved)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => undo.RevertTo(restore));
            Assert.Equal(UiText.GameChangesUnavailable, error.Message);
            Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
            Assert.Equal(history, undo.RevisionsFor(profile.Id).Select(r => r.Revision).OrderBy(r => r.TxEntity.Value).ToArray());
            Assert.Equal(backup, UpdateRecords.Read<StoredVersion>(conn.Db, key));
            Assert.Equal(Fingerprint(before, target), Fingerprint(conn.Db, target));
            Assert.False(field.TryGetValue(LoadoutItem.Load(conn.Db, target), out _));
        }
        else
        {
            await undo.RevertTo(restore);
            Assert.NotEqual(before.BasisTxId, conn.Db.BasisTxId);
            Assert.True(field.TryGetValue(LoadoutItem.Load(conn.Db, target), out var restored));
            Assert.Equal(file.Id, restored);
            Assert.Equal(Fingerprint(desired, target), Fingerprint(conn.Db, target));
        }

        Assert.Equal(Fingerprint(before, file.Id), Fingerprint(conn.Db, file.Id));
        foreach (var id in members.Append(parent.Id).Where(id => id != target))
            Assert.Equal(Fingerprint(before, id), Fingerprint(conn.Db, id));
    }

    private static string[] Fingerprint(IDb db, EntityId id)
    {
        var rows = new List<string>();
        foreach (var row in db.Datoms(id).GetAVEnumerable())
            rows.Add($"{row.A}/{row.ValueType}/{Convert.ToHexString(row.Value.Span)}");
        return rows.Order(StringComparer.Ordinal).ToArray();
    }
}
