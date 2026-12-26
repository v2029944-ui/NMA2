using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Collections;
using NexusMods.DataModel.Undo;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.IndexSegments;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using GameInstallMetadata = NexusMods.Sdk.Games.GameInstallMetadata;

namespace NexusMods.UI.Tests;

/// <summary>
/// Independent regressions for the two direct collection descriptor fields:
/// <see cref="NexusCollectionLoadoutGroup.LibraryFile"/> and
/// <see cref="NexusCollectionBundledLoadoutGroup.CollectionLibraryFile"/>.
/// Each refusal is paired with a control that differs in exactly one condition, so the cause is isolated.
/// </summary>
[Collection("NMA2 batch database")]
public sealed class DescriptorIsolationTests
{
    [Fact]
    public async Task MissingMemberDescriptorFailsOnlyBecauseOfCollectionLibraryFile()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var conn = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var library = services.GetRequiredService<ILibraryService>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Target");
        var (parentId, memberIds, descriptorId) = await InstallCollectionAsync(services, fixture, conn, profile.LoadoutId);
        var memberId = memberIds[0];

        // Only the participant points to a second descriptor; the parent keeps the available original.
        var otherId = await AddPlainFileAsync(services, fixture, "other-member.bin");
        await RetargetDirectAsync(conn, memberId, bundled: true, descriptorId, otherId);
        var undo = new UndoService(conn);
        var marker = await TakeSnapshotAsync(conn, profile.Id);
        var restore = Assert.Single(undo.RevisionsFor(profile.Id), row => row.Revision.TxEntity == marker).Revision;

        await DetachDirectAsync(conn, memberId, bundled: true, otherId);
        await library.RemoveLibraryItems([LibraryItem.Load(conn.Db, otherId)], GarbageCollectorRunMode.DoNotRun);

        var before = conn.Db;
        // Preconditions: the parent still has another available descriptor; only the member reference is missing.
        Assert.True(LibraryItem.Load(before, descriptorId).IsValid());
        Assert.True(TryGetDirect(before, parentId, bundled: false, out var parentDescriptor));
        Assert.Equal(descriptorId, parentDescriptor);
        Assert.True(TryGetDirect(before, memberIds[1], bundled: true, out var otherMemberDescriptor));
        Assert.Equal(descriptorId, otherMemberDescriptor);
        Assert.False(TryGetDirect(before, memberId, bundled: true, out _));
        Assert.False(LibraryItem.Load(before, otherId).IsValid());
        var history = undo.RevisionsFor(profile.Id).Select(row => row.Revision).OrderBy(row => row.TxEntity.Value).ToArray();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => undo.RevertTo(restore));

        Assert.Equal("The revision references a missing library item.", error.Message);
        Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
        Assert.Equal(history, undo.RevisionsFor(profile.Id).Select(row => row.Revision).OrderBy(row => row.TxEntity.Value).ToArray());
        Assert.False(TryGetDirect(conn.Db, memberId, bundled: true, out _));
        Assert.True(TryGetDirect(conn.Db, parentId, bundled: false, out var parentStill));
        Assert.Equal(descriptorId, parentStill);
        Assert.False(LibraryItem.Load(conn.Db, otherId).IsValid());
        Assert.Equal(Fingerprint(before, parentId), Fingerprint(conn.Db, parentId));
        Assert.Equal(Fingerprint(before, memberId), Fingerprint(conn.Db, memberId));
        Assert.Equal(Fingerprint(before, descriptorId), Fingerprint(conn.Db, descriptorId));
        Assert.Equal(Fingerprint(before, profile.Id), Fingerprint(conn.Db, profile.Id));
    }

    [Fact]
    public async Task MissingParentDescriptorFailsOnlyBecauseOfLibraryFile()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var conn = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var library = services.GetRequiredService<ILibraryService>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Target");
        var (parentId, memberIds, descriptorId) = await InstallCollectionAsync(services, fixture, conn, profile.LoadoutId);
        var memberId = memberIds[0];

        // Only the parent points to a second descriptor; every participant keeps the available original.
        var otherId = await AddPlainFileAsync(services, fixture, "other-parent.bin");
        await RetargetDirectAsync(conn, parentId, bundled: false, descriptorId, otherId);
        var undo = new UndoService(conn);
        var marker = await TakeSnapshotAsync(conn, profile.Id);
        var restore = Assert.Single(undo.RevisionsFor(profile.Id), row => row.Revision.TxEntity == marker).Revision;

        await DetachDirectAsync(conn, parentId, bundled: false, otherId);
        await library.RemoveLibraryItems([LibraryItem.Load(conn.Db, otherId)], GarbageCollectorRunMode.DoNotRun);

        var before = conn.Db;
        Assert.True(LibraryItem.Load(before, descriptorId).IsValid());
        Assert.True(TryGetDirect(before, memberId, bundled: true, out var memberDescriptor));
        Assert.Equal(descriptorId, memberDescriptor);
        Assert.False(TryGetDirect(before, parentId, bundled: false, out _));
        Assert.False(LibraryItem.Load(before, otherId).IsValid());
        var history = undo.RevisionsFor(profile.Id).Select(row => row.Revision).OrderBy(row => row.TxEntity.Value).ToArray();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => undo.RevertTo(restore));

        Assert.Equal("The revision references a missing library item.", error.Message);
        Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
        Assert.Equal(history, undo.RevisionsFor(profile.Id).Select(row => row.Revision).OrderBy(row => row.TxEntity.Value).ToArray());
        Assert.False(TryGetDirect(conn.Db, parentId, bundled: false, out _));
        Assert.True(TryGetDirect(conn.Db, memberId, bundled: true, out var memberStill));
        Assert.Equal(descriptorId, memberStill);
        Assert.False(LibraryItem.Load(conn.Db, otherId).IsValid());
        Assert.Equal(Fingerprint(before, parentId), Fingerprint(conn.Db, parentId));
        Assert.Equal(Fingerprint(before, memberId), Fingerprint(conn.Db, memberId));
        Assert.Equal(Fingerprint(before, descriptorId), Fingerprint(conn.Db, descriptorId));
        Assert.Equal(Fingerprint(before, profile.Id), Fingerprint(conn.Db, profile.Id));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DirectDescriptorFieldRespectsUnmanagedTargetGame(bool bundled, bool unmanaged)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var conn = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Target");
        var (parentId, memberIds, descriptorId) = await InstallCollectionAsync(services, fixture, conn, profile.LoadoutId);
        var targetId = bundled ? memberIds[0] : parentId;

        var undo = new UndoService(conn);
        var marker = await TakeSnapshotAsync(conn, profile.Id);
        var restore = Assert.Single(undo.RevisionsFor(profile.Id), row => row.Revision.TxEntity == marker).Revision;
        var desired = conn.Db;
        await DetachDirectAsync(conn, targetId, bundled, descriptorId);

        if (unmanaged)
        {
            using var mark = conn.BeginTransaction();
            mark.Add(descriptorId, LocalFile.TargetGame, PreviewActionFixture.ProtectedGame);
            await mark.Commit();
        }

        var before = conn.Db;
        Assert.True(LibraryItem.Load(before, descriptorId).IsValid());
        Assert.False(TryGetDirect(before, targetId, bundled, out _));
        if (unmanaged)
        {
            Assert.True(LocalFile.TargetGame.TryGetValue(LocalFile.Load(before, descriptorId), out var game));
            Assert.Equal(PreviewActionFixture.ProtectedGame, game);
            var history = undo.RevisionsFor(profile.Id).Select(row => row.Revision).OrderBy(row => row.TxEntity.Value).ToArray();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => undo.RevertTo(restore));

            Assert.Equal(UiText.GameChangesUnavailable, error.Message);
            Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
            Assert.Equal(history, undo.RevisionsFor(profile.Id).Select(row => row.Revision).OrderBy(row => row.TxEntity.Value).ToArray());
            Assert.False(TryGetDirect(conn.Db, targetId, bundled, out _));
        }
        else
        {
            await undo.RevertTo(restore);
            Assert.NotEqual(before.BasisTxId, conn.Db.BasisTxId);
            Assert.True(TryGetDirect(conn.Db, targetId, bundled, out var restored));
            Assert.Equal(descriptorId, restored);
            Assert.Equal(Fingerprint(desired, targetId), Fingerprint(conn.Db, targetId));
        }

        foreach (var id in memberIds.Append(parentId).Append(descriptorId).Where(id => id != targetId))
            Assert.Equal(Fingerprint(before, id), Fingerprint(conn.Db, id));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DirectDescriptorFieldRespectsReservedParentArchive(bool bundled, bool reserved)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var conn = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var library = services.GetRequiredService<ILibraryService>();
        var fileSystem = services.GetRequiredService<IFileSystem>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Target");
        var (parentId, memberIds, descriptorId) = await InstallCollectionAsync(services, fixture, conn, profile.LoadoutId);
        var targetId = bundled ? memberIds[0] : parentId;

        // A nested descriptor: the direct field points to a file inside a parent archive.
        var archivePath = VersionCatalogTests.Archive(fixture.Root, "outer", "1.0", "inner");
        var outer = await library.AddLocalFile(fileSystem.FromUnsanitizedFullPath(archivePath));
        var nested = Assert.Single(LibraryArchive.Load(conn.Db, outer.Id).Children);
        await RetargetDirectAsync(conn, targetId, bundled, descriptorId, nested.Id);
        Assert.True(TryGetDirect(conn.Db, targetId, bundled, out var retargeted));
        Assert.Equal(nested.Id, retargeted);

        var undo = new UndoService(conn);
        var marker = await TakeSnapshotAsync(conn, profile.Id);
        var restore = Assert.Single(undo.RevisionsFor(profile.Id), row => row.Revision.TxEntity == marker).Revision;
        var desired = conn.Db;
        await DetachDirectAsync(conn, targetId, bundled, nested.Id);

        var preReserve = conn.Db;
        var reserveKey = UpdateRecords.ReserveKey(LibraryItemId.From(outer.Id));
        var backup = new StoredVersion(outer.Id.Value, preReserve.BasisTxId.Value, DateTimeOffset.MaxValue, null);
        if (reserved)
        {
            using var reserve = conn.BeginTransaction();
            UpdateRecords.Save(reserve, preReserve, reserveKey, backup);
            await reserve.Commit();
        }

        var before = conn.Db;
        Assert.True(LibraryItem.Load(before, nested.Id).IsValid());
        Assert.True(LibraryItem.Load(before, descriptorId).IsValid());
        Assert.False(TryGetDirect(before, targetId, bundled, out _));
        if (reserved)
            Assert.Equal(backup, UpdateRecords.Read<StoredVersion>(before, reserveKey));

        if (reserved)
        {
            var history = undo.RevisionsFor(profile.Id).Select(row => row.Revision).OrderBy(row => row.TxEntity.Value).ToArray();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => undo.RevertTo(restore));

            Assert.Equal(UiText.GameChangesUnavailable, error.Message);
            Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
            Assert.Equal(history, undo.RevisionsFor(profile.Id).Select(row => row.Revision).OrderBy(row => row.TxEntity.Value).ToArray());
            Assert.False(TryGetDirect(conn.Db, targetId, bundled, out _));
            Assert.Equal(backup, UpdateRecords.Read<StoredVersion>(conn.Db, reserveKey));
        }
        else
        {
            await undo.RevertTo(restore);
            Assert.NotEqual(before.BasisTxId, conn.Db.BasisTxId);
            Assert.True(TryGetDirect(conn.Db, targetId, bundled, out var restored));
            Assert.Equal(nested.Id, restored);
            Assert.Equal(Fingerprint(desired, targetId), Fingerprint(conn.Db, targetId));
        }

        foreach (var id in memberIds.Append(parentId).Append(descriptorId).Append(outer.Id).Append(nested.Id).Where(id => id != targetId))
            Assert.Equal(Fingerprint(before, id), Fingerprint(conn.Db, id));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DirectDescriptorFieldRespectsLockedLinkedRecordOfAnotherProfile(bool bundled, bool retireForeign)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var conn = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Target");
        var (parentId, memberIds, descriptorId) = await InstallCollectionAsync(services, fixture, conn, profile.LoadoutId);
        var targetId = bundled ? memberIds[0] : parentId;

        // A live LibraryLinkedLoadoutItem in another profile references the descriptor used by the direct field.
        var otherId = await AddArchiveAsync(services, fixture, "foreign-link");
        var sibling = await manager.CreateLoadout(NmaFixture.Game(services), "Sibling");
        await manager.InstallItem(LibraryItem.Load(conn.Db, otherId), sibling.LoadoutId);
        var foreignLink = Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(conn.Db, otherId));
        Assert.Equal(sibling.LoadoutId, foreignLink.AsLoadoutItem().LoadoutId);

        await RetargetDirectAsync(conn, targetId, bundled, descriptorId, otherId);
        var undo = new UndoService(conn);
        var marker = await TakeSnapshotAsync(conn, profile.Id);
        var restore = Assert.Single(undo.RevisionsFor(profile.Id), row => row.Revision.TxEntity == marker).Revision;
        var desired = conn.Db;
        await DetachDirectAsync(conn, targetId, bundled, otherId);

        if (retireForeign) await RetireAsync(conn, fixture, sibling.LoadoutId);

        var before = conn.Db;
        Assert.True(LibraryItem.Load(before, otherId).IsValid());
        Assert.False(TryGetDirect(before, targetId, bundled, out _));
        var stillLinked = Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(before, otherId));
        Assert.Equal(foreignLink.Id, stillLinked.Id);
        Assert.Equal(sibling.LoadoutId, stillLinked.AsLoadoutItem().LoadoutId);

        if (retireForeign)
        {
            var history = undo.RevisionsFor(profile.Id).Select(row => row.Revision).OrderBy(row => row.TxEntity.Value).ToArray();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => undo.RevertTo(restore));

            Assert.Equal(UiText.GameChangesUnavailable, error.Message);
            Assert.Equal(before.BasisTxId, conn.Db.BasisTxId);
            Assert.Equal(history, undo.RevisionsFor(profile.Id).Select(row => row.Revision).OrderBy(row => row.TxEntity.Value).ToArray());
            Assert.False(TryGetDirect(conn.Db, targetId, bundled, out _));
            Assert.Equal(foreignLink.Id, Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(conn.Db, otherId)).Id);
        }
        else
        {
            await undo.RevertTo(restore);
            Assert.NotEqual(before.BasisTxId, conn.Db.BasisTxId);
            Assert.True(TryGetDirect(conn.Db, targetId, bundled, out var restored));
            Assert.Equal(otherId, restored);
            Assert.Equal(Fingerprint(desired, targetId), Fingerprint(conn.Db, targetId));
            Assert.Equal(foreignLink.Id, Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(conn.Db, otherId)).Id);
        }

        foreach (var id in memberIds.Append(parentId).Append(descriptorId).Append(otherId).Append(sibling.Id).Append(foreignLink.Id).Where(id => id != targetId))
            Assert.Equal(Fingerprint(before, id), Fingerprint(conn.Db, id));
    }

    private static async Task<(EntityId ParentId, EntityId[] MemberIds, EntityId DescriptorId)> InstallCollectionAsync(
        IServiceProvider services, NmaFixture fixture, IConnection conn, LoadoutId profile)
    {
        var (descriptor, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var parent = await InstallCollectionJob.Create(services, profile, descriptor, revision, required);
        var members = conn.Db.Datoms(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, descriptor.Id)
            .Select(row => row.E).OrderBy(id => id.Value).ToArray();
        Assert.NotEmpty(members);
        return (parent.Id, members, descriptor.Id);
    }

    private static async Task<EntityId> AddPlainFileAsync(IServiceProvider services, NmaFixture fixture, string name)
    {
        var path = Path.Combine(fixture.Root.FullName, name);
        await File.WriteAllBytesAsync(path, [0x4E, 0x4D, 0x41, 0x32]);
        var fileSystem = services.GetRequiredService<IFileSystem>();
        var source = await services.GetRequiredService<ILibraryService>().AddLocalFile(fileSystem.FromUnsanitizedFullPath(path));
        return source.Id;
    }

    private static async Task<EntityId> AddArchiveAsync(IServiceProvider services, NmaFixture fixture, string name)
    {
        var path = VersionCatalogTests.Archive(fixture.Root, name, "1.0", name);
        var fileSystem = services.GetRequiredService<IFileSystem>();
        var source = await services.GetRequiredService<ILibraryService>().AddLocalFile(fileSystem.FromUnsanitizedFullPath(path));
        return source.Id;
    }

    private static async Task<EntityId> TakeSnapshotAsync(IConnection conn, EntityId profile)
    {
        using var snapshot = conn.BeginTransaction();
        snapshot.Add(EntityId.From(TxId.Tmp.Value), LoadoutSnapshot.Snapshot, profile);
        await snapshot.Commit();
        return EntityId.From(conn.Db.BasisTxId.Value);
    }

    private static bool TryGetDirect(IDb db, EntityId target, bool bundled, out EntityId id)
    {
        var item = LoadoutItem.Load(db, target);
        return bundled
            ? NexusCollectionBundledLoadoutGroup.CollectionLibraryFile.TryGetValue(item, out id)
            : NexusCollectionLoadoutGroup.LibraryFile.TryGetValue(item, out id);
    }

    private static async Task RetargetDirectAsync(IConnection conn, EntityId target, bool bundled, EntityId from, EntityId to)
    {
        using var tx = conn.BeginTransaction();
        if (bundled)
        {
            tx.Retract(target, NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, from);
            tx.Add(target, NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, to);
        }
        else
        {
            tx.Retract(target, NexusCollectionLoadoutGroup.LibraryFile, from);
            tx.Add(target, NexusCollectionLoadoutGroup.LibraryFile, to);
        }

        await tx.Commit();
    }

    private static async Task DetachDirectAsync(IConnection conn, EntityId target, bool bundled, EntityId descriptor)
    {
        using var tx = conn.BeginTransaction();
        if (bundled) tx.Retract(target, NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, descriptor);
        else tx.Retract(target, NexusCollectionLoadoutGroup.LibraryFile, descriptor);
        await tx.Commit();
    }

    private static async Task RetireAsync(IConnection conn, NmaFixture fixture, LoadoutId profile)
    {
        using var edit = conn.BeginTransaction();
        var imported = new GameInstallMetadata.New(edit)
        {
            Store = GameStore.ManuallyAdded,
            Path = Path.Combine(fixture.Root.FullName, "absent"),
            GameId = PreviewActionFixture.ProtectedNexusId,
            Name = "Synthetic retired",
        };
        edit.Add(profile, Loadout.Installation, imported.Id);
        await edit.Commit();
        var retired = Loadout.Load(conn.Db, profile);
        Assert.True(retired.IsValid());
        Assert.Equal(PreviewActionFixture.ProtectedNexusId, retired.Installation.GameId);
    }

    private static string[] Fingerprint(IDb db, EntityId id)
    {
        var rows = new List<string>();
        foreach (var row in db.Datoms(id).GetAVEnumerable())
            rows.Add($"{row.A}/{row.ValueType}/{Convert.ToHexString(row.Value.Span)}");
        return rows.Order(StringComparer.Ordinal).ToArray();
    }
}
