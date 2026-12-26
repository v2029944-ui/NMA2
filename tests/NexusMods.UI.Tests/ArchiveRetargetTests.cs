using NexusMods.Abstractions.Loadouts;
using NexusMods.DataModel.Undo;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.IndexSegments;
using NexusMods.MnemonicDB.Abstractions.Query;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ArchiveRetargetTests
{
    [Theory]
    [InlineData("available")]
    [InlineData("reserved")]
    [InlineData("retired")]
    [InlineData("unmanaged")]
    public async Task RestoringChangedLinkChecksDestinationWithoutDeletingTheGroup(string condition)
    {
        await using var lab = new PreviewActionFixture();
        var conn = lab.Connection;
        var a = await lab.Manager.CreateLoadout(lab.Game, "A");
        var b = await lab.Manager.CreateLoadout(lab.Game, "B");
        var shared = await lab.Archive("original");
        var alternate = await lab.Archive("alternate");
        var link = await lab.Install(a.LoadoutId, shared);
        var sibling = await lab.Install(b.LoadoutId, shared);
        var undo = new UndoService(conn);
        using var seed = conn.BeginTransaction();
        seed.Add(EntityId.From(TxId.Tmp.Value), LoadoutSnapshot.Snapshot, a.Id);
        await seed.Commit();
        var key = EntityId.From(conn.Db.BasisTxId.Value);
        var revision = Assert.Single(undo.RevisionsFor(a.Id), row => row.Revision.TxEntity == key).Revision;

        using var change = conn.BeginTransaction();
        change.Retract(link.Id, LibraryLinkedLoadoutItem.LibraryItem, shared.Id);
        change.Add(link.Id, LibraryLinkedLoadoutItem.LibraryItem, alternate.Id);
        await change.Commit();
        if (condition == "retired") await lab.Retire(b.LoadoutId);
        if (condition == "reserved")
        {
            var db = conn.Db;
            var backup = new StoredVersion(shared.Id.Value, db.BasisTxId.Value, DateTimeOffset.MaxValue, null);
            using var reserve = conn.BeginTransaction();
            UpdateRecords.Save(reserve, db, UpdateRecords.ReserveKey(LibraryItemId.From(shared.Id)), backup);
            await reserve.Commit();
        }

        if (condition == "unmanaged")
        {
            using var mark = conn.BeginTransaction();
            mark.Add(shared.Id, LocalFile.TargetGame, PreviewActionFixture.ProtectedGame);
            await mark.Commit();
        }

        var before = conn.Db;
        Assert.Equal(link.Id, Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(before, alternate.Id)).Id);
        Assert.Equal(sibling.Id, Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(before, shared.Id)).Id);
        if (condition == "available")
        {
            await undo.RevertTo(revision);
            Assert.NotEqual(before.BasisTxId, conn.Db.BasisTxId);
            Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(conn.Db, alternate.Id));
            var restored = Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(conn.Db, shared.Id),
                row => row.AsLoadoutItem().LoadoutId == a.LoadoutId);
            Assert.Equal(link.Id, restored.Id);
        }
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => undo.RevertTo(revision));
            Assert.Equal(UiText.GameChangesUnavailable, error.Message);
            Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
            Assert.Equal(Fingerprint(before, link.Id), Fingerprint(conn.Db, link.Id));
            Assert.Equal(link.Id, Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(conn.Db, alternate.Id)).Id);
        }

        foreach (var id in new[] { shared.Id, alternate.Id, b.Id, sibling.Id })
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
