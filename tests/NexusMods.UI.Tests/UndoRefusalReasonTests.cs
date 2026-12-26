using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Sdk.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.DataModel.Undo;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.IndexSegments;
using NexusMods.MnemonicDB.Abstractions.Query;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class UndoRefusalReasonTests
{
    private static string[] Fingerprint(IDb db, EntityId id)
    {
        var values = new List<string>();
        foreach (var row in db.Datoms(id).GetAVEnumerable())
            values.Add($"{row.A}/{row.ValueType}/{Convert.ToHexString(row.Value.Span)}");
        return values.Order(StringComparer.Ordinal).ToArray();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task HistoricalSnapshotRefusalIsAtomicAndIdentifiesTheCause(bool foreign, bool reverse)
    {
        await using var lab = new PreviewActionFixture();
        var conn = lab.Connection;
        var first = await lab.Manager.CreateLoadout(lab.Game, "first");
        var second = await lab.Manager.CreateLoadout(lab.Game, "second");
        var (a, b) = reverse ? (second, first) : (first, second);
        var undo = new UndoService(conn);
        var owner = foreign ? b.Id : a.Id;
        using var seed = conn.BeginTransaction();
        var temp = seed.TempId();
        _ = new LoadoutItem.New(seed, temp) { LoadoutId = a.LoadoutId, Name = "original" };
        seed.Add(EntityId.From(TxId.Tmp.Value), LoadoutSnapshot.Snapshot, owner);
        var item = (await seed.Commit())[temp];
        var key = EntityId.From(conn.Db.BasisTxId.Value);
        var revision = Assert.Single(undo.RevisionsFor(owner), x => x.Revision.TxEntity == key).Revision;
        using var edit = conn.BeginTransaction();
        edit.Add(item, LoadoutItem.Name, "edited");
        if (!foreign) edit.Add(item, LoadoutItem.Loadout, b.Id);
        await edit.Commit();
        var before = conn.Db;
        Assert.NotEqual(key, EntityId.From(before.BasisTxId.Value));
        Assert.Equal(foreign ? a.LoadoutId : b.LoadoutId, LoadoutItem.Load(before, item).LoadoutId);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => undo.RevertTo(revision with { EntityId = a.Id }));
        Assert.Equal(foreign
            ? "The revision does not belong to the loadout."
            : "Cannot restore an item with a conflicting owner.", error.Message);
        Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
        foreach (var id in new[] { a.Id, b.Id, item })
            Assert.Equal(Fingerprint(before, id), Fingerprint(conn.Db, id));
        Assert.Equal("edited", LoadoutItem.Load(conn.Db, item).Name);
    }

    [Fact]
    public async Task LastAppliedRevisionRejectsMissingArchiveBeforeCommit()
    {
        await using var lab = new PreviewActionFixture();
        var conn = lab.Connection;
        var a = await lab.Manager.CreateLoadout(lab.Game, "first");
        var archive = await lab.Archive("shared");
        var group = await lab.Install(a.LoadoutId, archive);
        var undo = new UndoService(conn);
        using var seed = conn.BeginTransaction();
        seed.Add(a.Id, Loadout.LastAppliedDateTime, DateTimeOffset.UtcNow);
        await seed.Commit();
        var key = EntityId.From(conn.Db.BasisTxId.Value);
        var revision = Assert.Single(undo.RevisionsFor(a.Id), x => x.Revision.TxEntity == key).Revision;
        using var edit = conn.BeginTransaction();
        edit.Delete(archive.Id, recursive: false);
        edit.Add(a.Id, Loadout.Name, "edited");
        await edit.Commit();
        var before = conn.Db;
        Assert.Empty(Fingerprint(before, archive.Id));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => undo.RevertTo(revision));
        Assert.Equal("The revision references a missing library item.", error.Message);
        Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
        foreach (var id in new[] { a.Id, group.Id, archive.Id })
            Assert.Equal(Fingerprint(before, id), Fingerprint(conn.Db, id));
        Assert.Equal("edited", Loadout.Load(conn.Db, a.Id).Name);
    }
}
