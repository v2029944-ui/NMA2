using System.Buffers.Binary;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using NexusMods.App.UI.Workbench;
using NexusMods.Sdk.Library;
using QoiSharp;

namespace NexusMods.App.UI.Pages.ModTools;

internal static class NmaImportArtwork
{
    public static async Task<Bitmap?> LoadAsync(NmaMod mod, CancellationToken token)
    {
        // Prefer the same thumbnail as NMA. A missing or damaged cache entry
        // must not hide a working cover inside the mod itself.
        return await TryLoad(mod.ReadThumbnail, cached: true, token).ConfigureAwait(false) ??
               await TryLoad(mod.ReadArchiveCover, cached: false, token).ConfigureAwait(false);
    }

    private static async Task<Bitmap?> TryLoad(Func<CancellationToken, Task<byte[]>>? read, bool cached,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (read == null) return null;
        try
        {
            var bytes = await read(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (bytes.Length is 0 or > PreviewImage.MaxBytes) return null;
            if (cached && bytes.AsSpan().StartsWith("qoif"u8)) return DecodeThumbnail(bytes);
            using var stream = new MemoryStream(PreviewImage.Render(bytes, thumbnail: true));
            return new Bitmap(stream);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return null;
        }
    }

    // The original ImagePipelines encoder writes RGBA thumbnails within 90 x 56.
    // Check the dimensions before asking QoiSharp to allocate the decoded pixels.
    private static unsafe Bitmap? DecodeThumbnail(byte[] bytes)
    {
        if (bytes.Length < 23 || bytes[12] != 4 || bytes[13] > 1 ||
            !bytes.AsSpan(^8).SequenceEqual("\0\0\0\0\0\0\0\u0001"u8)) return null;
        var width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(4));
        var height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(8));
        if (width is <= 0 or > 512 || height is <= 0 or > 512) return null;
        var image = QoiDecoder.Decode(bytes);
        if (image.Width != width || image.Height != height || image.Data.Length != width * height * 4)
            return null;

        // Avalonia copies the tightly packed pixel rows into its own immutable bitmap.
        fixed (byte* pixels = image.Data)
            return new Bitmap(PixelFormat.Rgba8888, AlphaFormat.Unpremul, (IntPtr)pixels,
                new PixelSize(width, height), new Vector(96, 96), width * 4);
    }
}
