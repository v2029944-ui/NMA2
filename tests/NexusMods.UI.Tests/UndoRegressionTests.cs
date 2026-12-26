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
public sealed class UndoRegressionTests
{
    private static string[] Fingerprint(IDb db, EntityId id)
    {
        var values = new List<string>();
        foreach (var row in db.Datoms(id).GetAVEnumerable())
            values.Add($"{row.A}/{row.ValueType}/{Convert.ToHexString(row.Value.Span)}");
        return values.Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public async Task HistoricalRestoreRecreatesDeletedItemsAndRetainsSharedObjectsAndOtherProfile()
    {
        await using var lab = new PreviewActionFixture();
        var conn = lab.Connection;
        var undo = new UndoService(conn);
        var a = await lab.Manager.CreateLoadout(lab.Game, "A");
        var b = await lab.Manager.CreateLoadout(lab.Game, "B");
        var common = await lab.Archive("shared");
        var first = await lab.Install(a.LoadoutId, common);
        var second = await lab.Install(b.LoadoutId, common);
        var marker = DateTimeOffset.UtcNow;
        using var seed = conn.BeginTransaction();
        var deleted = seed.TempId();
        _ = new LoadoutItem.New(seed, deleted) { LoadoutId = a.LoadoutId, Name = "old child", ParentId = first.Id };
        seed.Add(first.Id, LoadoutItem.Name, "old A");
        seed.Add(a.Id, Loadout.LastAppliedDateTime, marker);
        var result = await seed.Commit();
        var oldChild = result[deleted];
        var desired = conn.Db;
        var key = EntityId.From(desired.BasisTxId.Value);
        var revision = Assert.Single(undo.RevisionsFor(a.Id), v => v.Revision.TxEntity == key).Revision;
        using var edit = conn.BeginTransaction();
        edit.Delete(oldChild, recursive: false);
        edit.Add(first.Id, LoadoutItem.Name, "new A");
        edit.Add(second.Id, LoadoutItem.Name, "changed B");
        var added = edit.TempId();
        _ = new LoadoutItem.New(edit, added) { LoadoutId = a.LoadoutId, Name = "new child", ParentId = first.Id };
        var extra = (await edit.Commit())[added];
        var before = conn.Db;
        Assert.Empty(Fingerprint(before, oldChild));
        Assert.NotEmpty(Fingerprint(before, extra));
        Assert.Equal("new A", LoadoutItem.Load(before, first.Id).Name);
        Assert.Equal("changed B", LoadoutItem.Load(before, second.Id).Name);
        var other = LoadoutItem.FindByLoadout(before, b.LoadoutId).Select(x => x.Id)
            .Append(b.Id).Append(common.Id).Append(a.InstallationId).Distinct().ToArray();
        await undo.RevertTo(revision);
        var after = conn.Db;
        Assert.NotEqual(before.BasisTxId, after.BasisTxId);
        Assert.Equal("old A", LoadoutItem.Load(after, first.Id).Name);
        Assert.Equal(first.Id, LoadoutItem.Load(after, oldChild).ParentId.Value);
        Assert.Empty(Fingerprint(after, extra));
        var originalIds = LoadoutItem.FindByLoadout(desired, a.LoadoutId).Select(x => x.Id.Value).Order().ToArray();
        Assert.Equal(originalIds, LoadoutItem.FindByLoadout(after, a.LoadoutId).Select(x => x.Id.Value).Order().ToArray());
        foreach (var id in LoadoutItem.FindByLoadout(desired, a.LoadoutId).Select(x => x.Id))
            Assert.Equal(Fingerprint(desired, id), Fingerprint(after, id));
        foreach (var id in other)
            Assert.Equal(Fingerprint(before, id), Fingerprint(after, id));
        Assert.Equal("changed B", LoadoutItem.Load(after, second.Id).Name);
        Assert.Contains(undo.RevisionsFor(a.Id), v => v.Revision.TxEntity == EntityId.From(after.BasisTxId.Value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsForeignHistoricalRevisionOrTransferredItemWithoutCommit(bool foreign)
    {
        await using var lab = new PreviewActionFixture();
        var conn = lab.Connection;
        var a = await lab.Manager.CreateLoadout(lab.Game, "A");
        var b = await lab.Manager.CreateLoadout(lab.Game, "B");
        var undo = new UndoService(conn);
        using var seed = conn.BeginTransaction();
        var temp = seed.TempId();
        _ = new LoadoutItem.New(seed, temp) { LoadoutId = a.LoadoutId, Name = "owned" };
        seed.Add(foreign ? b.Id : a.Id, Loadout.LastAppliedDateTime, DateTimeOffset.UtcNow);
        var item = (await seed.Commit())[temp];
        var key = EntityId.From(conn.Db.BasisTxId.Value);
        var revision = Assert.Single(undo.RevisionsFor(foreign ? b.Id : a.Id), x => x.Revision.TxEntity == key).Revision;
        using var edit = conn.BeginTransaction();
        edit.Add(item, LoadoutItem.Name, "later");
        if (!foreign) edit.Add(item, LoadoutItem.Loadout, b.Id);
        await edit.Commit();
        var before = conn.Db;
        await Assert.ThrowsAsync<InvalidOperationException>(() => undo.RevertTo(revision with { EntityId = a.Id }));
        Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
        Assert.Equal(Fingerprint(before, item), Fingerprint(conn.Db, item));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExplicitSnapshotRestoresProfileNameWithoutWritingRetiredSibling(bool siblingAddedLater)
    {
        await using var lab = new PreviewActionFixture();
        var conn = lab.Connection;
        var a = await lab.Manager.CreateLoadout(lab.Game, "alpha");
        var archive = await lab.Archive("shared");
        var first = await lab.Install(a.LoadoutId, archive);
        var undo = new UndoService(conn);

        async Task<LoadoutRevision> TakeRevision()
        {
            using var snapshot = conn.BeginTransaction();
            snapshot.Add(EntityId.From(TxId.Tmp.Value), LoadoutSnapshot.Snapshot, a.Id);
            await snapshot.Commit();
            var requested = EntityId.From(conn.Db.BasisTxId.Value);
            return Assert.Single(undo.RevisionsFor(a.Id), x => x.Revision.TxEntity == requested).Revision;
        }

        var early = siblingAddedLater ? await TakeRevision() : (LoadoutRevision?)null;
        var b = await lab.Manager.CreateLoadout(lab.Game, "beta");
        var second = await lab.Install(b.LoadoutId, archive);
        var target = early ?? await TakeRevision();
        var retired = await lab.Retire(b.LoadoutId);
        using (var rename = conn.BeginTransaction())
        {
            rename.Add(a.Id, Loadout.Name, "alpha-later");
            await rename.Commit();
        }

        var before = conn.Db;
        var desired = conn.AsOf(TxId.From(target.TxEntity.Value));
        Assert.Equal("alpha", Loadout.Load(desired, a.Id).Name);
        Assert.Equal("alpha-later", Loadout.Load(before, a.Id).Name);
        var both = LibraryLinkedLoadoutItem.FindByLibraryItem(before, archive.Id).Select(x => x.Id.Value).Order().ToArray();
        Assert.Contains(first.Id.Value, both);
        Assert.Contains(second.Id.Value, both);
        var protectedIds = LoadoutItem.FindByLoadout(before, retired.Id).Select(x => x.Id)
            .Concat(LibraryArchive.Load(before, archive.Id).Children.Select(x => x.Id))
            .Append(retired.Id).Append(retired.InstallationId).Append(archive.Id).Append(a.InstallationId).Distinct().ToArray();

        await undo.RevertTo(target);

        var after = conn.Db;
        Assert.Equal("alpha", Loadout.Load(after, a.Id).Name);
        Assert.NotEqual(before.BasisTxId, after.BasisTxId);
        Assert.Equal(both, LibraryLinkedLoadoutItem.FindByLibraryItem(after, archive.Id).Select(x => x.Id.Value).Order().ToArray());
        Assert.Equal(LoadoutItem.FindByLoadout(before, retired.Id).Select(x => x.Id.Value).Order().ToArray(),
            LoadoutItem.FindByLoadout(after, retired.Id).Select(x => x.Id.Value).Order().ToArray());
        foreach (var id in protectedIds)
            Assert.Equal(Fingerprint(before, id), Fingerprint(after, id));
    }

    [Fact]
    public async Task ChangedBasisRejectsTheSnapshotEvenIfProfileAIsUnchanged()
    {
        await using var lab = new PreviewActionFixture();
        var conn = lab.Connection;
        var a = await lab.Manager.CreateLoadout(lab.Game, "alpha");
        var b = await lab.Manager.CreateLoadout(lab.Game, "beta");
        var earlier = conn.Db;
        using (var change = conn.BeginTransaction())
        {
            change.Add(b.Id, Loadout.Name, "other edit");
            await change.Commit();
        }
        var before = conn.Db;
        Assert.NotEqual(earlier.BasisTxId, before.BasisTxId);
        Assert.Equal(Fingerprint(earlier, a.Id), Fingerprint(before, a.Id));
        var undo = new UndoService(conn);
        var method = typeof(UndoService).GetMethod("RestoreAtBasisAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.NotNull(method);
        var restore = method.CreateDelegate<Func<LoadoutRevision, IDb, Task>>(undo);
        var current = new LoadoutRevision(a.Id, EntityId.From(earlier.BasisTxId.Value), DateTimeOffset.UnixEpoch);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => restore(current, earlier));
        Assert.Equal("The database changed while preparing the restore.", error.Message);
        Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
        Assert.Equal("other edit", Loadout.Load(conn.Db, b.Id).Name);
        Assert.Equal(Fingerprint(before, a.Id), Fingerprint(conn.Db, a.Id));
    }

    [Fact]
    public async Task RestoresOnlyTheOwnedGroupPriority()
    {
        await using var lab = new PreviewActionFixture();
        var conn = lab.Connection;
        var a = await lab.Manager.CreateLoadout(lab.Game, "alpha");
        var b = await lab.Manager.CreateLoadout(lab.Game, "beta");
        var sameFile = await lab.Archive("shared");
        var first = await lab.Install(a.LoadoutId, sameFile);
        var second = await lab.Install(b.LoadoutId, sameFile);
        var undo = new UndoService(conn);
        using var seed = conn.BeginTransaction();
        var left = seed.TempId();
        var right = seed.TempId();
        _ = new LoadoutItemGroupPriority.New(seed, left)
            { LoadoutId = a.LoadoutId, TargetId = first.Id, Priority = ConflictPriority.From(42) };
        _ = new LoadoutItemGroupPriority.New(seed, right)
            { LoadoutId = b.LoadoutId, TargetId = second.Id, Priority = ConflictPriority.From(44) };
        seed.Add(EntityId.From(TxId.Tmp.Value), LoadoutSnapshot.Snapshot, a.Id);
        var rows = await seed.Commit();
        var earlier = conn.Db;
        var key = EntityId.From(earlier.BasisTxId.Value);
        var revision = Assert.Single(undo.RevisionsFor(a.Id), x => x.Revision.TxEntity == key).Revision;
        using var modify = conn.BeginTransaction();
        modify.Add(rows[left], LoadoutItemGroupPriority.Priority, ConflictPriority.From(58));
        modify.Add(rows[right], LoadoutItemGroupPriority.Priority, ConflictPriority.From(60));
        await modify.Commit();
        var before = conn.Db;
        await undo.RevertTo(revision);
        Assert.Equal(Fingerprint(earlier, rows[left]), Fingerprint(conn.Db, rows[left]));
        Assert.Equal(Fingerprint(before, rows[right]), Fingerprint(conn.Db, rows[right]));
        Assert.Equal(Fingerprint(before, sameFile.Id), Fingerprint(conn.Db, sameFile.Id));
    }

    [Fact]
    public async Task RefusesToRestoreAReferenceToAMissingSharedArchive()
    {
        await using var lab = new PreviewActionFixture();
        var conn = lab.Connection;
        var a = await lab.Manager.CreateLoadout(lab.Game, "alpha");
        var shared = await lab.Archive("shared");
        var group = await lab.Install(a.LoadoutId, shared);
        var undo = new UndoService(conn);
        using var seed = conn.BeginTransaction();
        seed.Add(EntityId.From(TxId.Tmp.Value), LoadoutSnapshot.Snapshot, a.Id);
        await seed.Commit();
        var key = EntityId.From(conn.Db.BasisTxId.Value);
        var revision = Assert.Single(undo.RevisionsFor(a.Id), x => x.Revision.TxEntity == key).Revision;
        using var modify = conn.BeginTransaction();
        modify.Delete(shared.Id, recursive: false);
        modify.Add(a.Id, Loadout.Name, "later");
        await modify.Commit();
        var before = conn.Db;
        Assert.Empty(Fingerprint(before, shared.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => undo.RevertTo(revision));
        Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
        Assert.Equal(Fingerprint(before, group.Id), Fingerprint(conn.Db, group.Id));
        Assert.Equal("later", Loadout.Load(conn.Db, a.Id).Name);
    }
}
