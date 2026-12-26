using NexusMods.Features.Updates;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewUpdateLookupTests
{
    [Fact]
    public async Task AutomaticLookupsIgnoreUnavailableGamesAndKeepUnrelatedPages()
    {
        await using var lab = new PreviewActionFixture();
        var former = await lab.Manager.CreateLoadout(lab.Game, "former");
        var active = await lab.Manager.CreateLoadout(lab.Game, "active");
        var single = await lab.Archive("single");
        var common = await lab.Archive("shared");
        var other = await lab.Archive("independent");
        await lab.Install(former.LoadoutId, single);
        await lab.Install(former.LoadoutId, common);
        await lab.Install(active.LoadoutId, common);
        await lab.Install(active.LoadoutId, other);
        var catalog = VersionCatalog.For(lab.Services);
        var rows = await catalog.ReadAsync(null, default);
        var choices = rows.Select(row =>
        {
            var number = row.File.Id.Value == single.Id ? 111 : row.File.Id.Value == common.Id ? 222 : 333;
            return row with { File = row.File with { FileName = $"Sample-{number}-1-0-1751245300.zip" } };
        }).ToArray();
        var game = active.Installation.GameId;
        var initial = VersionCatalog.LocalPageLookups(lab.Connection.Db, choices, null);
        Assert.Equal(3, initial.Count);
        Assert.Contains((111u, game), initial);
        Assert.Contains((222u, game), initial);
        Assert.Contains((333u, game), initial);

        await lab.Retire(former.LoadoutId);
        var db = lab.Connection.Db;
        Assert.Equal((333u, game), Assert.Single(VersionCatalog.LocalPageLookups(db, choices, null)));
        Assert.Equal((333u, game), Assert.Single(VersionCatalog.LocalPageLookups(db, choices, game)));
        Assert.Empty(VersionCatalog.LocalPageLookups(db, choices, PreviewActionFixture.ProtectedNexusId));
        Assert.Equal(db.BasisTxId, lab.Connection.Db.BasisTxId);
    }
}
