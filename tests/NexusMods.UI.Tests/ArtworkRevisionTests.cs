using System.IO.Compression;
using Avalonia.Media.Imaging;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ArtworkRevisionTests(AvaloniaApp app)
{
    [Fact]
    public async Task ReplacingOnlyTheFallbackPictureShowsTheNewCoverOnAnExistingRow()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var lab = new NmaFixture();
        await using var services = lab.Open();
        var catalog = VersionCatalog.For(services);
        async Task<ModDetails> Import(string version, int palette)
        {
            var path = VersionCatalogTests.Archive(lab.Root, "Harbor", version, "dock", [1, 2, 3]);
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                using var fallback = archive.CreateEntry("Screenshots/Water.png").Open();
                fallback.Write(VersionArt.Cover(palette));
            }

            return Assert.Single(await catalog.AddArchivesAsync([path], default)).Info;
        }

        var old = await Import("1.0", 1);
        var updated = await Import("2.0", 2);
        Assert.Equal(2, old.Pictures.Count);
        Assert.Equal(2, updated.Pictures.Count);
        Assert.Equal(old.Family, updated.Family);
        Assert.Equal(old.Anchor, updated.Anchor);
        Assert.Equal(old.Cover, updated.Cover);
        Assert.NotEqual(old.Pictures[1], updated.Pictures[1]);
        var covers = Path.Combine(lab.Root.FullName, "covers");
        var art = new ModArtwork(services, covers);
        var first = await art.LoadAsync(old, null, default);
        var reference = await new ModArtwork(services, covers).LoadAsync(updated, null, default);
        Assert.False(Encode(first).SequenceEqual(Encode(reference)));
        var current = await art.LoadAsync(updated, null, default);
        Assert.Equal(Encode(reference), Encode(current));
        var identical = updated with { Pictures = updated.Pictures.ToArray() };
        Assert.Same(current, await art.LoadAsync(identical, null, default));
        using var personal = new MemoryStream(VersionArt.FullCover(3));
        await art.SaveAsync(updated, personal, default);
        var chosen = await art.LoadAsync(updated, null, default);
        Assert.False(Encode(reference).SequenceEqual(Encode(chosen)));
        Assert.Equal(Encode(chosen), Encode(await art.LoadAsync(old, null, default)));
        art.Reset(updated);
        Assert.Equal(Encode(reference), Encode(await art.LoadAsync(updated, null, default)));
        Assert.Equal(Encode(first), Encode(await art.LoadAsync(old, null, default)));
    }

    private static byte[] Encode(Bitmap bitmap)
    {
        using var result = new MemoryStream();
        bitmap.Save(result);
        return result.ToArray();
    }
}
