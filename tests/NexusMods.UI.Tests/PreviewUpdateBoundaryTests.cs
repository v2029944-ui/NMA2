using NexusMods.Abstractions.Loadouts;
using NexusMods.Features.Updates;
using NexusMods.Sdk.Localization;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewUpdateBoundaryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUpdateCannotRewriteARelationToAProtectedPeer(bool undo)
    {
        await using var lab = new PreviewActionFixture();
        var active = await lab.Manager.CreateLoadout(lab.Game, "active");
        var former = await lab.Manager.CreateLoadout(lab.Game, "former");
        var first = await lab.Archive("ordinary");
        var next = await lab.Archive("ordinary", "2.0");
        var peer = await lab.Archive("shared");
        await lab.Install(active.LoadoutId, first);
        await lab.Install(active.LoadoutId, peer);
        await lab.Install(former.LoadoutId, peer);
        var catalog = VersionCatalog.For(lab.Services);
        var rows = await catalog.ReadAsync(active.LoadoutId, default);
        var update = Assert.Single(rows, row => row.File.Id.Value == first.Id);
        var peerRow = Assert.Single(rows, row => row.File.Id.Value == peer.Id);
        Assert.True(update.HasUpdate);
        Assert.Equal(next.Id, update.Next!.Id.Value);
        await catalog.RelateAsync(update.File, peerRow.File, RelationKind.Companion, FollowRule.Notify);
        if (undo)
        {
            await catalog.UpdateBatchAsync([update], false, false, default);
            Assert.True(catalog.CanUndo(Assert.Single(catalog.History())));
        }

        var relation = Assert.Single(catalog.Relations());
        var original = undo ? next.Id : first.Id;
        Assert.Equal(original.Value, relation.Primary);
        await lab.Retire(former.LoadoutId);
        var before = lab.Connection.Db;
        lab.Collector.ClearReceivedCalls();
        if (undo)
        {
            var receipt = Assert.Single(catalog.History());
            Assert.False(catalog.CanUndo(receipt));
            await Assert.ThrowsAsync<InvalidOperationException>(() => catalog.UndoAsync(receipt.Id, default));
        }
        else
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                catalog.UpdateBatchAsync([update], false, false, default));
            Assert.Equal(UiText.GameChangesUnavailable, error.Message);
            Assert.Empty(catalog.History());
        }

        Assert.Equal(before.BasisTxId, lab.Connection.Db.BasisTxId);
        Assert.Equal(relation, Assert.Single(catalog.Relations()));
        Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(lab.Connection.Db, original));
        Assert.Equal(2, LibraryLinkedLoadoutItem.FindByLibraryItem(lab.Connection.Db, peer.Id).Count);
        Assert.Empty(lab.Collector.ReceivedCalls());
    }

    [Fact]
    public async Task ALocalPageNumberDoesNotResolveAnUnavailableGameFromAStaleRow()
    {
        await using var lab = new PreviewActionFixture();
        var former = await lab.Manager.CreateLoadout(lab.Game, "former");
        var archive = await lab.Archive("sample");
        await lab.Install(former.LoadoutId, archive);
        var catalog = VersionCatalog.For(lab.Services);
        var row = Assert.Single(await catalog.ReadAsync(former.LoadoutId, default));
        var file = row.File with { FileName = "Sample-47531-1-0-1751245300.zip" };
        Assert.Equal(47531u, ModDetails.PageNumber(file.FileName));
        Assert.Null(file.PageId);
        Assert.True(file.IsInstalled(former.LoadoutId));

        await lab.Retire(former.LoadoutId);
        var before = lab.Connection.Db.BasisTxId;
        Assert.Null(catalog.PageUri(file, former.LoadoutId));
        Assert.Equal(before, lab.Connection.Db.BasisTxId);
    }
}
