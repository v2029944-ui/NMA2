using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;
using Avalonia;
using Avalonia.Platform;
using NexusMods.App.UI.Extensions;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.UI.Tests.Framework;
using SkiaSharp;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ArchiveCoverDecoderTests
{
    // The fixture initializes the headless Skia platform. No window or profile is needed.
    public ArchiveCoverDecoderTests(AvaloniaApp app) => ArgumentNullException.ThrowIfNull(app);

    [Theory]
    [InlineData(4096, 4096, 640, 640)]
    [InlineData(4096, 1, 640, 1)]
    [InlineData(1, 4096, 1, 640)]
    [InlineData(1536, 1024, 640, 427)]
    [InlineData(32, 48, 32, 48)]
    public async Task ScalesTheWholePngWithinTheDisplayBounds(int width, int height, int expectedWidth, int expectedHeight)
    {
        using var cover = await ArchiveCoverDecoder.DecodeAsync("Folder/Фото.PnG", Png(width, height), default);
        Assert.Equal(new PixelSize(expectedWidth, expectedHeight), cover.PixelSize);
        Assert.Equal(PixelFormat.Bgra8888, cover.Format);
        using var copy = cover.ToSkiaBitmap();
        Assert.Equal(SKColors.Red, copy.GetPixel(0, 0));
        Assert.Equal(SKColors.Red, copy.GetPixel(expectedWidth - 1, expectedHeight - 1));
    }

    [Theory]
    [InlineData(1, "RGBW")]
    [InlineData(2, "GRWB")]
    [InlineData(3, "WBGR")]
    [InlineData(4, "BWRG")]
    [InlineData(5, "RBGW")]
    [InlineData(6, "BRWG")]
    [InlineData(7, "WGBR")]
    [InlineData(8, "GWRB")]
    public async Task PreservesAllFourCornersInExifOrientation(int orientation, string corners)
    {
        var bytes = Jpeg(orientation);
        using var cover = await ArchiveCoverDecoder.DecodeAsync(orientation < 5 ? "a.JPG" : "b.Jpeg", bytes, default);
        Assert.Equal(orientation < 5 ? new PixelSize(64, 32) : new PixelSize(32, 64), cover.PixelSize);
        using var copy = cover.ToSkiaBitmap();
        for (var index = 0; index < corners.Length; index++)
        {
            var color = copy.GetPixel((index % 2 * 2 + 1) * copy.Width / 4, (index / 2 * 2 + 1) * copy.Height / 4);
            var actual = color switch
            {
                { Red: > 220, Green: < 40, Blue: < 40 } => 'R',
                { Red: < 40, Green: > 220, Blue: < 40 } => 'G',
                { Red: < 40, Green: < 40, Blue: > 220 } => 'B',
                { Red: > 220, Green: > 220, Blue: > 220 } => 'W',
                _ => '?',
            };
            Assert.Equal(corners[index], actual);
        }
    }

    [Fact]
    public async Task EnforcesTheInputLimitAtTheLastByteOfAnOtherwiseValidPng()
    {
        var png = Png(2, 2);
        var padding = 8 * 1024 * 1024 - png.Length - 12;
        using var cover = await ArchiveCoverDecoder.DecodeAsync("a.png", InsertChunk(png, "teST", padding), default);
        Assert.Equal(new PixelSize(2, 2), cover.PixelSize);
        await RejectAsync("a.png", InsertChunk(png, "teST", padding + 1));
    }

    [Fact]
    public async Task RejectsEitherAxisAboveTheLimitEvenAtSmallPixelCounts()
    {
        await RejectAsync("a.png", Png(4097, 1));
        await RejectAsync("b.png", Png(1, 4097));
    }

    [Fact]
    public async Task RejectsEmptyOrMislabeledInputAndAnUnsupportedImage()
    {
        var png = Png(4, 3);
        await RejectAsync("a.png", []);
        await RejectAsync("a.png", Jpeg(1));
        await RejectAsync("a.jpeg", png);
        await RejectAsync("a.png.exe", png);
        await RejectAsync("a.webp", png);
        await RejectAsync("a.jpg", "GIF89a"u8.ToArray());
        await RejectAsync("a.png", [0xff, 0xd8, 0xff, 0xd9]);
    }

    [Theory]
    [InlineData("acTL", 8)]
    [InlineData("fcTL", 26)]
    [InlineData("fdAT", 4)]
    public async Task RefusesAnimationChunksEvenIfTheStaticFrameDecodes(string type, int length)
    {
        await RejectAsync("cover.png", InsertChunk(Png(3, 2), type, length));
    }

    [Fact]
    public async Task RefusesBadChecksumsMissingTrailersAndBadCompressedPixels()
    {
        var png = Png(16, 16);
        var jpeg = Jpeg(1);
        await RejectAsync("a.jpg", jpeg[..^2]);
        await RejectAsync("a.jpg", [.. jpeg, .. jpeg]);
        await RejectAsync("a.png", png[..^12]);
        var corrupt = png.ToArray();
        corrupt[^1] ^= 1;
        await RejectAsync("a.png", corrupt);

        // Keep the IDAT checksum valid so a full pixel decode is required to catch the corrupt zlib header.
        var offset = png.AsSpan().IndexOf("IDAT"u8);
        Assert.True(offset >= 4);
        var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset - 4));
        png[offset + 4] = 0;
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(offset + 4 + length), Crc32.HashToUInt32(png.AsSpan(offset, 4 + length)));
        await RejectAsync("a.png", png);
    }

    [Fact]
    public async Task CancellationAndDecodeFailuresDoNotOccupyAThumbnailSlot()
    {
        var png = Png(4, 3);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ArchiveCoverDecoder.DecodeAsync("a.png", png, cancellation.Token));
            await RejectAsync("a.png", png[..^1]);
        }

        using var cover = await ArchiveCoverDecoder.DecodeAsync("a.png", png, default);
        Assert.Equal(new PixelSize(4, 3), cover.PixelSize);
    }

    [Fact]
    public async Task FifthLiveBitmapIsRejectedUntilOneIsDisposedExactlyOnce()
    {
        var png = Png(16, 8);
        using var first = await ArchiveCoverDecoder.DecodeAsync("a.png", png, default);
        using var second = await ArchiveCoverDecoder.DecodeAsync("b.png", png, default);
        using var third = await ArchiveCoverDecoder.DecodeAsync("c.png", png, default);
        using var fourth = await ArchiveCoverDecoder.DecodeAsync("d.png", png, default);
        await RejectAsync("e.png", png);
        first.Dispose();
        first.Dispose();
        using var replacement = await ArchiveCoverDecoder.DecodeAsync("e.png", png, default);
        Assert.Equal(new PixelSize(16, 8), replacement.PixelSize);
        await RejectAsync("f.png", png);
    }

    private static async Task RejectAsync(string name, byte[] bytes)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ArchiveCoverDecoder.DecodeAsync(name, bytes, default).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    private static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Red);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] InsertChunk(byte[] png, string type, int length)
    {
        var output = new byte[png.Length + 12 + length];
        const int afterHeader = 33;
        png.AsSpan(0, afterHeader).CopyTo(output);
        var chunk = output.AsSpan(afterHeader);
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)length);
        Encoding.ASCII.GetBytes(type, chunk[4..]);
        if (type == "acTL") chunk[11] = 1;
        if (type == "teST") "acTL"u8.CopyTo(chunk[8..]);
        BinaryPrimitives.WriteUInt32BigEndian(chunk[(8 + length)..], Crc32.HashToUInt32(chunk.Slice(4, length + 4)));
        png.AsSpan(afterHeader).CopyTo(chunk[(12 + length)..]);
        return output;
    }

    private static byte[] Jpeg(int orientation)
    {
        using var image = new SKBitmap(64, 32);
        image.Erase(SKColors.Red);
        image.Erase(SKColors.Lime, new SKRectI(32, 0, 64, 16));
        image.Erase(SKColors.Blue, new SKRectI(0, 16, 32, 32));
        image.Erase(SKColors.White, new SKRectI(32, 16, 64, 32));
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 100);
        // APP1 with a little-endian TIFF directory and one Orientation tag.
        return
        [
            0xff, 0xd8, 0xff, 0xe1, 0, 34, .. "Exif\0\0II"u8, 42, 0, 8, 0, 0, 0, 1, 0,
            0x12, 1, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0, .. data.AsSpan()[2..],
        ];
    }
}
