using System.Buffers.Binary;
using System.IO.Hashing;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using NexusMods.App.UI.Workbench;
using SkiaSharp;

namespace NexusMods.App.UI.Pages.MyGames;

internal static class ArchiveCoverDecoder
{
    private const int MaxEdge = 4096;
    private const int DisplayEdge = 640;

    // Bound queued input as well as retained thumbnails. No view waits for another view to close.
    private static readonly SemaphoreSlim Capacity = new(4, 4);
    private static readonly SemaphoreSlim Decoder = new(1, 1);

    /// <summary>The caller owns the returned bitmap and must dispose it on replacement or dismissal.</summary>
    internal static async Task<Bitmap> DecodeAsync(string entryName, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (bytes.Length is 0 or > PreviewImage.MaxBytes) throw new InvalidDataException();
        var format = Path.GetExtension(entryName) switch
        {
            var ext when ".png".Equals(ext, StringComparison.OrdinalIgnoreCase) => SKEncodedImageFormat.Png,
            var ext when ".jpg".Equals(ext, StringComparison.OrdinalIgnoreCase) ||
                         ".jpeg".Equals(ext, StringComparison.OrdinalIgnoreCase) => SKEncodedImageFormat.Jpeg,
            _ => throw new InvalidDataException(),
        };

        if (!await Capacity.WaitAsync(0, cancellationToken).ConfigureAwait(false)) throw new InvalidDataException();

        Bitmap cover;
        try
        {
            await Decoder.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cover = await Task.Run(() => Decode(format, bytes, cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Decoder.Release();
            }
        }
        catch
        {
            Capacity.Release();
            throw;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            cover.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
        }

        return cover;
    }

    private static CoverBitmap Decode(SKEncodedImageFormat format, ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        using var data = SKData.CreateCopy(bytes.Span);
        var input = data.AsSpan();
        if (format == SKEncodedImageFormat.Png)
            ValidatePng(input, token);
        else
            ValidateJpeg(input, token);

        token.ThrowIfCancellationRequested();
        using var codec = RequireCodec(SKCodec.Create(data));
        var size = codec.Info;
        if (codec.EncodedFormat != format || codec.FrameCount > 1 ||
            size.Width is <= 0 or > MaxEdge || size.Height is <= 0 or > MaxEdge)
            throw new InvalidDataException();

        // At most 4096² pixels, with a fixed four-byte stride per pixel even on 16-bit input.
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var source = new SKBitmap();
        if (!source.TryAllocPixels(info) || codec.GetPixels(info, source.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException();

        token.ThrowIfCancellationRequested();
        source.SetImmutable();
        using var image = SKImage.FromBitmap(source);
        var origin = codec.EncodedOrigin;
        var sideways = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or
            SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var scale = Math.Min(1d, (double)DisplayEdge / Math.Max(size.Width, size.Height));
        var width = Math.Max(1, (int)Math.Round(size.Width * scale));
        var height = Math.Max(1, (int)Math.Round(size.Height * scale));
        using var tile = new SKBitmap(sideways ? height : width, sideways ? width : height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(tile);
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(tile.Width / 2f, tile.Height / 2f);
        if (origin is SKEncodedOrigin.TopRight or SKEncodedOrigin.BottomLeft or
            SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightBottom) canvas.Scale(-1f, 1f);
        canvas.RotateDegrees(origin switch
        {
            SKEncodedOrigin.BottomRight or SKEncodedOrigin.BottomLeft => 180,
            SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop => 90,
            SKEncodedOrigin.LeftBottom or SKEncodedOrigin.RightBottom => -90,
            _ => 0,
        });
        var target = SKRect.Create(-width / 2f, -height / 2f, width, height);
        canvas.DrawImage(image, target, new SKSamplingOptions(SKFilterMode.Linear));
        token.ThrowIfCancellationRequested();
        return new CoverBitmap(tile);
    }

    // Native codec discovery can return a null handle for malformed inputs.
    private static SKCodec RequireCodec(SKCodec? codec) => codec ?? throw new InvalidDataException();

    // A JPEG codec may stop at the first image in a concatenated stream. Skip length-prefixed
    // segments, since EXIF metadata can legitimately contain an embedded thumbnail.
    private static void ValidateJpeg(ReadOnlySpan<byte> input, CancellationToken token)
    {
        if (input is not [0xff, 0xd8, .., 0xff, 0xd9]) throw new InvalidDataException();
        input = input[2..^2];
        while (!input.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            var offset = input.IndexOf((byte)0xff);
            if (offset < 0 || offset == input.Length - 1) break;
            input = input[(offset + 1)..];
            var marker = input[0];
            if (marker == 0xff) continue;
            input = input[1..];
            if (marker is 0x00 or 0x01 or >= 0xd0 and <= 0xd7) continue;
            if (marker is 0xd8 or 0xd9 || input.Length < 2) throw new InvalidDataException();
            var length = BinaryPrimitives.ReadUInt16BigEndian(input);
            if (length < 2 || length > input.Length) throw new InvalidDataException();
            input = input[length..];
        }
    }

    // Some static PNG codecs only expose the first frame and ignore animation chunks or a missing trailer.
    private static void ValidatePng(ReadOnlySpan<byte> input, CancellationToken token)
    {
        if (input is not [137, 80, 78, 71, 13, 10, 26, 10, ..]) throw new InvalidDataException();
        input = input[8..];
        while (input.Length >= 12)
        {
            token.ThrowIfCancellationRequested();
            var length = BinaryPrimitives.ReadUInt32BigEndian(input);
            if (length > input.Length - 12) throw new InvalidDataException();
            var type = input.Slice(4, 4);
            var payload = input.Slice(4, (int)length + 4);
            var crc = BinaryPrimitives.ReadUInt32BigEndian(input[(payload.Length + 4)..]);
            if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8) ||
                Crc32.HashToUInt32(payload) != crc)
                throw new InvalidDataException();

            input = input[((int)length + 12)..];
            if (type.SequenceEqual("IEND"u8))
            {
                if (length != 0 || !input.IsEmpty) throw new InvalidDataException();
                return;
            }
        }

        throw new InvalidDataException();
    }

    private sealed class CoverBitmap(SKBitmap tile) : Bitmap(PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul,
        tile.GetPixels(), new PixelSize(tile.Width, tile.Height), new Vector(96, 96), tile.RowBytes)
    {
        private int _disposed;

        public override void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try
            {
                base.Dispose();
            }
            finally
            {
                Capacity.Release();
            }
        }
    }
}
