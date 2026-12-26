using NexusMods.Features.Updates;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewRelationGuardTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task BothEndsOfARuleAreRecheckedWhenAnArchiveAcquiresAProtectedOwner(bool primary, bool remove)
    {
        await using var lab = new PreviewActionFixture();
        var db = lab.Connection;
        var catalog = VersionCatalog.For(lab.Services);
        var active = await lab.Manager.CreateLoadout(lab.Game, "ordinary");
        var former = await lab.Manager.CreateLoadout(lab.Game, "former");
        var ordinary = await lab.Archive("Ordinary");
        var shared = await lab.Archive("Shared");
        await lab.Install(active.LoadoutId, ordinary);
        await lab.Install(active.LoadoutId, shared);
        await lab.Install(former.LoadoutId, shared);
        var rows = await catalog.ReadAsync(null, default);
        var ordinaryFile = Assert.Single(rows, row => row.File.Id.Value == ordinary.Id).File;
        var sharedFile = Assert.Single(rows, row => row.File.Id.Value == shared.Id).File;
        Assert.Equal(2, sharedFile.Uses.Count);

        Task<ModRelation> Relate() => catalog.RelateAsync(primary ? sharedFile : ordinaryFile,
            primary ? ordinaryFile : sharedFile, RelationKind.Translation, FollowRule.Notify);

        var control = await Relate();
        Assert.Equal(control, Assert.Single(catalog.Relations()));
        await catalog.UnlinkAsync(control);
        Assert.Empty(catalog.Relations());
        var stored = remove ? await Relate() : null;
        await lab.Retire(former.LoadoutId);
        var before = db.Db;
        lab.Collector.ClearReceivedCalls();

        await Assert.ThrowsAnyAsync<InvalidOperationException>(async () =>
        {
            if (stored != null) await catalog.UnlinkAsync(stored);
            else await Relate();
        });

        Assert.Equal(before.BasisTxId, db.Db.BasisTxId);
        if (stored != null) Assert.Equal(stored, Assert.Single(catalog.Relations()));
        else Assert.Empty(catalog.Relations());
        Assert.Empty(lab.Collector.ReceivedCalls());

        // A broken lookup of the protected profile must not count as authorization.
        var current = await catalog.ReadAsync(null, default);
        Assert.True(Assert.Single(current, row => row.File.Id.Value == shared.Id).File.IsReadOnly);
        Assert.False(Assert.Single(current, row => row.File.Id.Value == ordinary.Id).File.IsReadOnly);
    }
}
