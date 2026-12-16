using SkiaSharp;

namespace NexusMods.App.UI.Workbench;

/// <summary>Decode only supported formats within the existing cover limits. Retain the full
/// frame for the viewer and custom covers. Only list tiles are cropped.</summary>
internal static class PreviewImage
{
    internal const int MaxBytes = 8 * 1024 * 1024;
    private const int MaxEdge = 1400;

    internal static async Task<byte[]> ReadAsync(Stream source, CancellationToken token)
    {
        using var data = new MemoryStream();
        var buffer = new byte[65536];
        while (await source.ReadAsync(buffer, token).ConfigureAwait(false) is var count && count != 0)
        {
            if (data.Length + count > MaxBytes) throw new InvalidDataException("Image exceeds the cover limit");
            data.Write(buffer, 0, count);
        }
        return data.ToArray();
    }

    internal static byte[] Render(byte[] bytes, bool thumbnail = false, bool square = false)
    {
        if (bytes.Length is 0 or > MaxBytes) throw new InvalidDataException();
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException();
        var size = codec.Info;
        if (codec.EncodedFormat is not (SKEncodedImageFormat.Webp or SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg) ||
            size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 20_000_000)
            throw new InvalidDataException();
        var origin = codec.EncodedOrigin;
        var sideways = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or
            SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var width = sideways ? size.Height : size.Width;
        var height = sideways ? size.Width : size.Height;
        var scale = Math.Min(1f, (float)MaxEdge / Math.Max(width, height));
        var targetWidth = thumbnail ? (square ? 144 : 256) : Math.Max(1, (int)Math.Round(width * scale));
        var targetHeight = thumbnail ? 144 : Math.Max(1, (int)Math.Round(height * scale));
        if (thumbnail) scale = Math.Max((float)targetWidth / width, (float)targetHeight / height);

        using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException();
        using var image = SKImage.FromBitmap(bitmap);
        using var tile = new SKBitmap(targetWidth, targetHeight);
        using var canvas = new SKCanvas(tile);
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(targetWidth / 2f, targetHeight / 2f);
        if (origin is SKEncodedOrigin.TopRight or SKEncodedOrigin.BottomLeft or
            SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightBottom) canvas.Scale(-1f, 1f);
        canvas.RotateDegrees(origin switch
        {
            SKEncodedOrigin.BottomRight or SKEncodedOrigin.BottomLeft => 180,
            SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop => 90,
            SKEncodedOrigin.LeftBottom or SKEncodedOrigin.RightBottom => -90,
            _ => 0,
        });
        var x = size.Width * scale / 2;
        var y = size.Height * scale / 2;
        canvas.DrawImage(image, new SKRect(-x, -y, x, y), new SKSamplingOptions(SKFilterMode.Linear));
        using var result = tile.Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidDataException();
        if (result.Size > MaxBytes) throw new InvalidDataException();
        return result.ToArray();
    }
}
