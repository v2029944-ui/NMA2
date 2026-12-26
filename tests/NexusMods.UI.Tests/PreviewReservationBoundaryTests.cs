using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewReservationBoundaryTests
{
    [Fact]
    public async Task RetryingAStaleSelectionCannotInstallAHiddenArchiveOrInvokeAnInstaller()
    {
        await using var lab = new PreviewActionFixture();
        var target = await lab.Manager.CreateLoadout(lab.Game, "ordinary");
        var source = await lab.Archive("earlier");
        var db = lab.Connection;
        using (var tx = db.BeginTransaction())
        {
            tx.Add(source.Id, LocalFile.TargetGame, PreviewActionFixture.ProtectedGame);
            await tx.Commit();
        }

        var original = db.Db;
        var stale = LibraryItem.Load(original, source.Id);
        var key = UpdateRecords.ReserveKey(stale.LibraryItemId);
        var backup = new StoredVersion(source.Id.Value, original.BasisTxId.Value, DateTimeOffset.MaxValue, null);
        using (var tx = db.BeginTransaction())
        {
            tx.Retract(source.Id, LocalFile.TargetGame, PreviewActionFixture.ProtectedGame);
            tx.Retract(source.Id, LocalFile.OriginalPath, source.OriginalPath);
            UpdateRecords.Save(tx, original, key, backup);
            await tx.Commit();
        }

        var before = db.Db;
        Assert.True(stale.IsValid());
        Assert.False(LocalFile.Load(before, source.Id).IsValid());
        Assert.True(LibraryFile.Load(before, source.Id).IsValid());
        var installer = Substitute.For<ILibraryItemInstaller>();
        var fallback = Substitute.For<ILibraryItemInstaller>();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var error = await Record.ExceptionAsync(async () =>
                await lab.Manager.InstallItem(stale, target.LoadoutId, installer: installer, fallbackInstaller: fallback));
            Assert.NotNull(error);
            Assert.Multiple(
                () => Assert.Equal(UiText.GameChangesUnavailable, Assert.IsType<InvalidOperationException>(error.GetBaseException()).Message),
                () => Assert.Empty(installer.ReceivedCalls()),
                () => Assert.Empty(fallback.ReceivedCalls()),
                () => Assert.Equal(before.BasisTxId, db.Db.BasisTxId),
                () => Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, source.Id)),
                () => Assert.Equal(backup, UpdateRecords.Read<StoredVersion>(db.Db, key)));
        }

        var active = await lab.Archive("available");
        var installed = await lab.Install(target.LoadoutId, active);
        Assert.Equal(target.LoadoutId, installed.AsLoadoutItem().LoadoutId);
        Assert.Equal(backup, UpdateRecords.Read<StoredVersion>(db.Db, key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReservationBetweenStagingAndCommitKeepsTheArchiveAndItsBytes(bool reserveChild)
    {
        await using var lab = new PreviewActionFixture();
        var target = await lab.Manager.CreateLoadout(lab.Game, "target");
        Assert.Single(lab.Collector.ReceivedCalls());
        await lab.Collector.Received(1).RunAsync();
        lab.Collector.ClearReceivedCalls();
        var keep = await lab.Install(target.LoadoutId, await lab.Archive("keep"));
        var source = await lab.Archive("delayed");
        var connection = lab.Connection;
        var db = connection.Db;
        var entry = Assert.Single(LibraryArchive.Load(db, source.Id).Children);
        var hash = entry.AsLibraryFile().Hash;
        var store = lab.Services.GetRequiredService<IFileStore>();
        var bytes = await store.Load(hash, default);
        var reserved = reserveChild ? entry.Id : source.Id;
        var key = UpdateRecords.ReserveKey(LibraryItemId.From(reserved));
        var backup = new StoredVersion(reserved.Value, db.BasisTxId.Value, DateTimeOffset.MaxValue, null);

        using var pending = connection.BeginTransaction();
        await lab.Manager.StageInstallAsync(pending, LibraryItem.Load(db, source.Id), target.LoadoutId,
            keep.AsLoadoutItem().ParentId, "pending", null, default);
        Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(connection.Db, source.Id));
        using (var reserve = connection.BeginTransaction())
        {
            UpdateRecords.Save(reserve, db, key, backup);
            await reserve.Commit();
        }

        var winner = connection.Db;
        var failure = await Record.ExceptionAsync(async () => await pending.Commit());
        Assert.NotNull(failure);
        Assert.Equal(UiText.GameChangesUnavailable, Assert.IsType<InvalidOperationException>(failure.GetBaseException()).Message);
        var after = connection.Db;
        Assert.Equal(winner.BasisTxId, after.BasisTxId);
        Assert.Equal(backup, UpdateRecords.Read<StoredVersion>(after, key));
        Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(after, source.Id));
        Assert.True(LoadoutItemGroup.Load(after, keep.Id).IsValid());
        Assert.Equal(entry.Id, Assert.Single(LibraryArchive.Load(after, source.Id).Children).Id);
        Assert.Equal(bytes, await store.Load(hash, default));
        Assert.Empty(lab.Collector.ReceivedCalls());
    }
}
