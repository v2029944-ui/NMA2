using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewIndirectLinkTests
{
    [Fact]
    public async Task AFormerProfileReferencingAnEntryRetainsItsContainer()
    {
        await using var lab = new PreviewActionFixture();
        var profile = await lab.Manager.CreateLoadout(lab.Game, "former");
        var archive = await lab.Archive("container");
        var group = await lab.Install(profile.LoadoutId, archive);
        var file = Assert.Single(LibraryArchive.Load(lab.Connection.Db, archive.Id).Children);
        using (var tx = lab.Connection.BeginTransaction())
        {
            tx.Add(group.Id, LibraryLinkedLoadoutItem.LibraryItem, file.Id);
            await tx.Commit();
        }

        await lab.Retire(profile.LoadoutId);
        var basis = lab.Connection.Db;
        Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(basis, archive.Id));
        Assert.Equal(group.Id, Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(basis, file.Id)).Id);
        var rows = await VersionCatalog.For(lab.Services).ReadAsync(null, default);
        var row = Assert.Single(rows, item => item.File.Id.Value == archive.Id);
        Assert.True(row.File.IsReadOnly);
        Assert.False(row.CanClean);
        lab.Collector.ClearReceivedCalls();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            lab.Library.RemoveLibraryItems([LibraryItem.Load(basis, archive.Id)], GarbageCollectorRunMode.DoNotRun));
        Assert.Equal(UiText.GameChangesUnavailable, error.Message);
        Assert.Equal(basis.BasisTxId, lab.Connection.Db.BasisTxId);
        Assert.Equal(file.Id, Assert.Single(LibraryArchive.Load(lab.Connection.Db, archive.Id).Children).Id);
        Assert.Empty(lab.Collector.ReceivedCalls());
    }

    [Theory]
    [InlineData("Reorder")]
    [InlineData("Remove")]
    public async Task AForeignPriorityCannotChangeWithItsTargetGroup(string command)
    {
        await using var lab = new PreviewActionFixture();
        var active = await lab.Manager.CreateLoadout(lab.Game, "active");
        var former = await lab.Manager.CreateLoadout(lab.Game, "former");
        var source = await lab.Archive("source");
        var group = await lab.Install(active.LoadoutId, source);
        var rank = Assert.Single(LoadoutItemGroupPriority.FindByTarget(lab.Connection.Db, group.Id));
        using (var tx = lab.Connection.BeginTransaction())
        {
            tx.Add(rank.Id, LoadoutItemGroupPriority.Loadout, former.Id);
            await tx.Commit();
        }

        await lab.Retire(former.LoadoutId);
        var basis = lab.Connection.Db;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            if (command == "Reorder") await lab.Manager.LoseAllFileConflicts([rank.LoadoutItemGroupPriorityId]);
            else await lab.Manager.RemoveItems([group.LoadoutItemGroupId]);
        });
        Assert.Equal(UiText.GameChangesUnavailable, error.Message);
        Assert.Equal(basis.BasisTxId, lab.Connection.Db.BasisTxId);
        var saved = LoadoutItemGroupPriority.Load(lab.Connection.Db, rank.Id);
        Assert.Equal(former.LoadoutId, saved.LoadoutId);
        Assert.Equal(group.LoadoutItemGroupId, saved.TargetId);
        Assert.Equal(rank.Priority, saved.Priority);
        Assert.Equal(group.Id, Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(lab.Connection.Db, source.Id)).Id);
    }
}
