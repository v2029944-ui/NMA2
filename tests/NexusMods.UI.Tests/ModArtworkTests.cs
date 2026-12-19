using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using FluentAssertions;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.Hashing.xxHash3;
using SkiaSharp;

namespace NexusMods.UI.Tests;

public class ModArtworkTests(IServiceProvider services)
{
    [Theory]
    [InlineData("fomod/images/превью.webp", true)]
    [InlineData("Docs/ScreenShot 02.JPG", true)]
    [InlineData("Примеры/Скриншоты/Ну вот.jpeg", true)]
    [InlineData("images/обложка (1).png", true)]
    [InlineData("preview.png.bak", false)]
    [InlineData("Textures/door_diffuse.png", false)]
    [InlineData("Screenshots/video.mp4", false)]
    [InlineData("logo_normal.jpg", false)]
    public void RecognizesOnlyPreviewImages(string name, bool expected) =>
        (ArchivePictures.Rank(name) < 100).Should().Be(expected);

    [Theory]
    [InlineData(400, 600, 400, 600, SKEncodedImageFormat.Jpeg)]
    [InlineData(512, 512, 512, 512, SKEncodedImageFormat.Webp)]
    [InlineData(3200, 1600, 1400, 700, SKEncodedImageFormat.Png)]
    [InlineData(21, 39, 21, 39, SKEncodedImageFormat.Png)]
    public void PreservesTheImageBounds(int width, int height, int expectedWidth, int expectedHeight, SKEncodedImageFormat format)
    {
        using var source = new SKBitmap(width, height);
        source.Erase(SKColors.RoyalBlue);
        using var data = source.Encode(format, 94);
        var normalized = PreviewImage.Render(data.ToArray());
        using var view = SKBitmap.Decode(normalized);
        view.Width.Should().Be(expectedWidth);
        view.Height.Should().Be(expectedHeight);
        using var tile = SKBitmap.Decode(ModArtwork.Thumbnail(normalized));
        tile.Width.Should().Be(256);
        tile.Height.Should().Be(144);
    }

    [Fact]
    public async Task BrokenCoverFallsThroughAndCustomCoverSurvivesReloadWithoutTouchingArchive()
    {
        var root = Directory.CreateTempSubdirectory("NMA2-превью-");
        try
        {
            var path = VersionCatalogTests.Archive(root, "Двор", "1.0", "courtyard", [1, 2, 3]);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                using (var second = zip.CreateEntry("Screenshots/Street.jpg").Open()) second.Write(VersionArt.Cover(1));
                using (var duplicate = zip.CreateEntry("скрин_03.png").Open()) duplicate.Write(VersionArt.Cover(1));
                using (var texture = zip.CreateEntry("Textures/Wall.png").Open()) texture.Write(VersionArt.Cover(2));
            }
            var original = SHA256.HashData(File.ReadAllBytes(path));
            var file = (await new VersionCatalog(services).AddArchivesAsync([path], default)).Single();
            file.Info.Pictures.Should().HaveCount(2);
            var covers = Path.Combine(root.FullName, "Covers");
            var art = new ModArtwork(services, covers);
            var gallery = await art.GalleryAsync(file, default);
            gallery.Should().HaveCount(2);
            (await art.OpenAsync(file.Info, gallery[0], default)).Should().BeNull();
            (await art.OpenAsync(file.Info, gallery[1], default)).Should().NotBeNull();
            using var custom = new MemoryStream(VersionArt.Cover(3));
            await art.SaveAsync(file.Info, custom, default);
            var reopened = new ModArtwork(services, covers);
            var events = await reopened.GalleryAsync(file, default);
            events.Should().HaveCount(3);
            events[0].Kind.Should().Be(PictureKind.Personal);
            using var image = SKBitmap.Decode((await reopened.OpenAsync(file.Info, events[0], default))!);
            image.Width.Should().Be(384);
            image.Height.Should().Be(216);
            using var bad = new MemoryStream([3, 7, 1]);
            await FluentActions.Awaiting(() => reopened.SaveAsync(file.Info, bad, default))
                .Should().ThrowAsync<InvalidDataException>();
            reopened.HasPersonalCover(file.Info).Should().BeTrue();
            reopened.Reset(file.Info);
            reopened.HasPersonalCover(file.Info).Should().BeFalse();
            (await reopened.GalleryAsync(file, default)).Should().HaveCount(2);
            SHA256.HashData(File.ReadAllBytes(path)).Should().Equal(original);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void KeepsNumberedShotsInOrderAndIgnoresDuplicateArtwork()
    {
        var album = new ArchivePictures();
        string[] names = ["Icon.png", "Preview_10.jpeg", "preview_2.png", "Cover.jpg"];
        var hashes = names.Select((_, n) => new[] { (byte)n }.xxHash3()).ToArray();
        for (var i = 0; i < names.Length; i++)
            album.Add(ArchivePictures.Rank(names[i]), names[i], hashes[i]);
        album.Add(ArchivePictures.Rank("screenshot.jpg"), "screenshot.jpg", hashes[3]);
        album.ToArray().Should().Equal(hashes[3], hashes[2], hashes[1], hashes[0]);
    }

    [Fact]
    public async Task CapsLargeAlbumsAndPrefersTheDeclaredCoverRegardlessOfOrder()
    {
        var root = Directory.CreateTempSubdirectory("NMA2-gallery-");
        try
        {
            var path = VersionCatalogTests.Archive(root, "Долина", "1.0", "valley");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                for (byte i = 0; i < 80; i++)
                {
                    using var entry = zip.CreateEntry($"preview-{i}.jpg").Open();
                    entry.WriteByte(i);
                }
                using var cover = zip.CreateEntry("cover.png").Open();
                cover.Write(VersionArt.Cover(1));
            }
            var file = (await new VersionCatalog(services).AddArchivesAsync([path], default)).Single();
            file.Info.Pictures.Should().HaveCount(ArchivePictures.MaxCount);
            var art = new ModArtwork(services, root.FullName);
            var gallery = await art.GalleryAsync(file, default);
            (await art.OpenAsync(file.Info, gallery[0], default)).Should().NotBeNull();
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class Site(byte[] bytes) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public bool Offline { get; set; }
        public byte[] Image { get; set; } = bytes;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            request.Headers.Authorization.Should().BeNull();
            request.Headers.Contains("apikey").Should().BeFalse();
            request.Headers.Contains("Cookie").Should().BeFalse();
            if (Offline) throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Image) });
        }
    }

    [Fact]
    public async Task FullImageCacheReopensOfflineAndRejectsUnsupportedHostsAndOversizedResponses()
    {
        var root = Directory.CreateTempSubdirectory("NMA2-nexus-pictures-");
        try
        {
            using var site = new Site(VersionArt.Cover(2));
            using var http = new HttpClient(site);
            var uri = new Uri("https://staticdelivery.nexusmods.com/mods/demo.png?rev=42");
            var cache = new NexusPictures(root.FullName, http);
            foreach (var address in new[] { "https://example.com/test", "https://nexusmods.com.example.com/test",
                         "https://nexusmods.com:444/test", "http://staticdelivery.nexusmods.com/test" })
                (await cache.GetAsync(new Uri(address), default)).Should().BeNull();
            (await cache.GetAsync(uri, default, cachedOnly: true)).Should().BeNull();
            site.Requests.Should().Be(0);
            var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => cache.GetAsync(uri, default)));
            var bytes = results[0];
            bytes.Should().NotBeNull();
            foreach (var duplicate in results.Skip(1)) duplicate.Should().Equal(bytes!);
            site.Requests.Should().Be(1);
            var cached = root.GetFiles().Single();
            cached.Name.Should().MatchRegex(@"^[0-9A-F]{64}\.png$");
            var restarted = new NexusPictures(root.FullName, http);
            site.Offline = true;
            (await restarted.GetAsync(uri, default)).Should().Equal(bytes!);
            site.Requests.Should().Be(1);
            cached.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-16);
            (await restarted.GetAsync(uri, default)).Should().Equal(bytes!);
            site.Requests.Should().Be(2);
            File.WriteAllBytes(cached.FullName, [1, 2, 3]);
            site.Offline = false;
            (await restarted.GetAsync(uri, default)).Should().Equal(bytes!);
            site.Requests.Should().Be(3);
            site.Image = new byte[PreviewImage.MaxBytes + 1];
            (await restarted.GetAsync(new Uri(uri, "large.jpg"), default)).Should().BeNull();
            root.GetFiles().Should().HaveCount(1);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await FluentActions.Awaiting(() => cache.GetAsync(uri, cancel.Token)).Should().ThrowAsync<OperationCanceledException>();
        }
        finally { root.Delete(recursive: true); }
    }
}
