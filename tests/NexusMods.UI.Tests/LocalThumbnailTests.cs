using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class LocalThumbnailTests(AvaloniaApp app)
{
    [Fact]
    public async Task AVersionCardAndVisibleRowsShareOneLocalDecode()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var lab = new NmaFixture();
        await using var services = lab.Open();
        var path = VersionCatalogTests.Archive(lab.Root, "Fjord", "1.2", "fjord", VersionArt.FullCover(1));
        var file = Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([path], default));
        Assert.Null(file.PageId);
        Assert.Single(file.Info.Pictures);
        var art = ModArtwork.For(services);
        var tasks = Enumerable.Range(0, 24)
            .Select(n => Task.Run(() => art.LoadAsync(file.Info, null, default, n % 2 == 0 ? file : null)));
        var pictures = await Task.WhenAll(tasks);
        Assert.All(pictures, bitmap => Assert.Same(pictures[0], bitmap));
    }

    [Fact]
    public async Task BoundedLocalThumbnailsDoNotDisposeAVisibleRowOnEviction()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var lab = new NmaFixture();
        await using var services = lab.Open();
        var path = VersionCatalogTests.Archive(lab.Root, "Hill", "1.0", "hill", VersionArt.Cover(2));
        var file = Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([path], default));
        Assert.Single(file.Info.Pictures);
        var art = ModArtwork.For(services);
        var first = await art.LoadAsync(file.Info, null, default);
        for (var i = 0; i < 80; i++)
        {
            var other = file.Info with { Family = $"local/other-{i}" };
            await art.LoadAsync(other, null, default);
        }

        var reopened = await art.LoadAsync(file.Info, null, default);
        Assert.NotSame(first, reopened);
        using var previous = new MemoryStream();
        using var current = new MemoryStream();
        first.Save(previous);
        reopened.Save(current);
        Assert.NotEmpty(previous.ToArray());
        Assert.Equal(previous.ToArray(), current.ToArray());
    }
}
