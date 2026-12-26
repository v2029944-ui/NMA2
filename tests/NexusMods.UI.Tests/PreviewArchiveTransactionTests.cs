using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewArchiveTransactionTests
{
    [Fact]
    public async Task RemovingAnArchiveAndTwoEditableGroupsIsOneVisibleChange()
    {
        await using var lab = new PreviewActionFixture();
        var first = await lab.Manager.CreateLoadout(lab.Game, "first");
        var second = await lab.Manager.CreateLoadout(lab.Game, "second");
        var archive = await lab.Archive("shared");
        var other = await lab.Archive("independent");
        var keep = await lab.Install(first.LoadoutId, other);
        var a = await lab.Install(first.LoadoutId, archive);
        var b = await lab.Install(second.LoadoutId, archive);
        var before = lab.Connection.Db;
        Assert.Equal(2, LibraryLinkedLoadoutItem.FindByLibraryItem(before, archive.Id).Count);

        await lab.Library.RemoveLibraryItems([LibraryItem.Load(before, archive.Id)], GarbageCollectorRunMode.DoNotRun);

        var after = lab.Connection.Db;
        Assert.True(after.BasisTxId.Value > before.BasisTxId.Value);
        Assert.True(LibraryItem.Load(before, archive.Id).IsValid());
        Assert.False(LibraryItem.Load(after, archive.Id).IsValid());
        Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(after, archive.Id));
        for (var revision = before.BasisTxId.Value; revision <= after.BasisTxId.Value; revision++)
        {
            var basis = lab.Connection.AsOf(TxId.From(revision));
            var present = LibraryItem.Load(basis, archive.Id).IsValid();
            Assert.Equal(present, LoadoutItemGroup.Load(basis, a.Id).IsValid());
            Assert.Equal(present, LoadoutItemGroup.Load(basis, b.Id).IsValid());
            Assert.True(LoadoutItemGroup.Load(basis, keep.Id).IsValid());
            Assert.True(LibraryItem.Load(basis, other.Id).IsValid());
        }
    }

    [Fact]
    public async Task AFileInsideAProtectedArchiveIsRejectedBeforeTheInstallerRuns()
    {
        await using var lab = new PreviewActionFixture();
        var profile = await lab.Manager.CreateLoadout(lab.Game, "ordinary");
        var archive = await lab.Archive("protected");
        var child = Assert.Single(LibraryArchive.Load(lab.Connection.Db, archive.Id).Children);
        using (var tx = lab.Connection.BeginTransaction())
        {
            tx.Add(archive.Id, LocalFile.TargetGame, PreviewActionFixture.ProtectedGame);
            await tx.Commit();
        }

        var basis = lab.Connection.Db;
        var candidate = LibraryItem.Load(basis, child.Id);
        Assert.True(candidate.IsValid());
        var installer = Substitute.For<ILibraryItemInstaller>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await lab.Manager.InstallItem(candidate, profile.LoadoutId, installer: installer));

        Assert.Equal(UiText.GameChangesUnavailable, error.Message);
        Assert.Empty(installer.ReceivedCalls());
        Assert.Equal(basis.BasisTxId, lab.Connection.Db.BasisTxId);
        Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(lab.Connection.Db, child.Id));
        Assert.Single(LibraryArchive.Load(lab.Connection.Db, archive.Id).Children);
    }
}
