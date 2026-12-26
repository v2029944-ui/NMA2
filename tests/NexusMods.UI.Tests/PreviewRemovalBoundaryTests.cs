using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.GC;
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
public sealed class PreviewRemovalBoundaryTests
{
    [Fact]
    public async Task LibraryRemovalRejectsAnInstalledFileIdEvenWhenPassedAsALibraryItem()
    {
        await using var lab = new PreviewActionFixture();
        var profile = await lab.Manager.CreateLoadout(lab.Game, "Previous");
        var archive = await lab.Archive("Source");
        var ordinary = await lab.Archive("Independent");
        var group = await lab.Install(profile.LoadoutId, archive);
        var child = Assert.Single(group.Children);
        await lab.Retire(profile.LoadoutId);
        var before = lab.Connection.Db;
        var plain = LibraryItem.Load(before, ordinary.Id);
        var wrongKind = LibraryItem.Load(before, child.Id);
        Assert.True(plain.IsValid());
        Assert.False(wrongKind.IsValid());
        Assert.Equal(child.Id, wrongKind.LibraryItemId.Value);
        Assert.Equal(profile.LoadoutId, LoadoutItem.Load(before, child.Id).LoadoutId);
        var file = LoadoutFile.Load(before, child.Id);
        Assert.True(file.IsValid());
        var store = lab.Services.GetRequiredService<IFileStore>();
        var bytes = await store.Load(file.Hash, default);
        lab.Collector.ClearReceivedCalls();

        var error = await Record.ExceptionAsync(() =>
            lab.Library.RemoveLibraryItems([plain, wrongKind], GarbageCollectorRunMode.DoNotRun));

        var after = lab.Connection.Db;
        Assert.Multiple(
            () => Assert.Equal(UiText.GameChangesUnavailable, Assert.IsType<InvalidOperationException>(error).Message),
            () => Assert.Equal(before.BasisTxId, after.BasisTxId),
            () => Assert.True(LibraryItem.Load(after, ordinary.Id).IsValid()),
            () => Assert.True(LoadoutFile.Load(after, child.Id).IsValid()),
            () => Assert.Equal(child.Id, Assert.Single(LoadoutItemGroup.Load(after, group.Id).Children).Id),
            () => Assert.Empty(lab.Collector.ReceivedCalls()));
        Assert.Equal(profile.LoadoutId, LoadoutItem.Load(after, child.Id).LoadoutId);
        Assert.Equal(file.Hash, LoadoutFile.Load(after, child.Id).Hash);
        Assert.Equal(bytes, await store.Load(file.Hash, default));
    }

    [Fact]
    public async Task AStaleLibrarySelectionCannotDeleteAReserveWithOnlyHistoricalOwnership()
    {
        await using var lab = new PreviewActionFixture();
        var ordinary = await lab.Archive("Independent");
        var file = await lab.Archive("Reserved");
        var connection = lab.Connection;
        using (var owner = connection.BeginTransaction())
        {
            owner.Add(file.Id, LocalFile.TargetGame, PreviewActionFixture.ProtectedGame);
            await owner.Commit();
        }

        var original = connection.Db;
        var stale = LibraryItem.Load(original, file.Id);
        var key = UpdateRecords.ReserveKey(stale.LibraryItemId);
        var record = new StoredVersion(file.Id.Value, original.BasisTxId.Value, DateTimeOffset.MaxValue, null);
        using (var reserve = connection.BeginTransaction())
        {
            reserve.Retract(file.Id, LocalFile.OriginalPath, file.OriginalPath);
            reserve.Retract(file.Id, LocalFile.TargetGame, PreviewActionFixture.ProtectedGame);
            UpdateRecords.Save(reserve, original, key, record);
            await reserve.Commit();
        }

        var before = connection.Db;
        var plain = LibraryItem.Load(before, ordinary.Id);
        Assert.True(plain.IsValid());
        Assert.True(stale.IsValid());
        Assert.True(LibraryItem.Load(before, file.Id).IsValid());
        Assert.True(LibraryFile.Load(before, file.Id).IsValid());
        Assert.False(LocalFile.TargetGame.TryGetValue(LocalFile.Load(before, file.Id), out _));
        Assert.True(LocalFile.TargetGame.TryGetValue(LocalFile.Load(connection.AsOf(original.BasisTxId), file.Id), out var game));
        Assert.Equal(PreviewActionFixture.ProtectedGame, game);
        Assert.Equal(record, UpdateRecords.Read<StoredVersion>(before, key));
        var entry = Assert.Single(LibraryArchive.Load(before, file.Id).Children);
        var hash = entry.AsLibraryFile().Hash;
        var store = lab.Services.GetRequiredService<IFileStore>();
        var bytes = await store.Load(hash, default);
        lab.Collector.ClearReceivedCalls();

        var error = await Record.ExceptionAsync(() =>
            lab.Library.RemoveLibraryItems([plain, stale], GarbageCollectorRunMode.DoNotRun));

        var after = connection.Db;
        Assert.Multiple(
            () => Assert.Equal(UiText.GameChangesUnavailable, Assert.IsType<InvalidOperationException>(error).Message),
            () => Assert.Equal(before.BasisTxId, after.BasisTxId),
            () => Assert.True(LibraryItem.Load(after, ordinary.Id).IsValid()),
            () => Assert.True(LibraryFile.Load(after, file.Id).IsValid()),
            () => Assert.Equal(entry.Id, Assert.Single(LibraryArchive.Load(after, file.Id).Children).Id),
            () => Assert.Equal(record, UpdateRecords.Read<StoredVersion>(after, key)),
            () => Assert.Empty(lab.Collector.ReceivedCalls()));
        Assert.Equal(bytes, await store.Load(hash, default));
    }
}
