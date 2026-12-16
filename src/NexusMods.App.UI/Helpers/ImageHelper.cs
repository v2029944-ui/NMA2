using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;
using NexusMods.Sdk.Games;
using NexusMods.UI.Sdk.Icons;

namespace NexusMods.App.UI.Helpers;

/// <summary>
/// Shared utility for loading game images and creating IconValues.
/// </summary>
public static class ImageHelper
{
    // Bundled artwork is immutable. Profiles and tabs sharing a game can reuse the
    // same bitmap. A game leaving the registry must not be kept alive by this cache.
    private static readonly ConditionalWeakTable<IGameData, ConcurrentDictionary<(int Width, bool Tile), Lazy<Task<Bitmap>>>> Artwork = new();

    /// <summary>
    /// Loads a game icon as a Bitmap from the game's icon stream.
    /// </summary>
    /// <param name="game">The game to load the icon for.</param>
    /// <param name="width">The width to decode the image to.</param>
    /// <param name="logger">Logger for error handling.</param>
    /// <returns>A Bitmap if successful, null otherwise.</returns>
    public static ValueTask<Bitmap?> LoadGameIconAsync(IGameData? game, int width, ILogger logger) =>
        LoadAsync(game, width, tile: false, logger);

    internal static ValueTask<Bitmap?> LoadGameTileAsync(IGameData? game, int width, ILogger logger) =>
        LoadAsync(game, width, tile: true, logger);

    private static async ValueTask<Bitmap?> LoadAsync(IGameData? game, int width, bool tile, ILogger logger)
    {
        if (game is null)
            return null;

        var images = Artwork.GetOrCreateValue(game);
        var key = (width, tile);
        var load = images.GetOrAdd(key, static (size, source) => new Lazy<Task<Bitmap>>(() => Task.Run(async () =>
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size.Width);
            var asset = size.Tile ? source.TileImage : source.IconImage;
            await using var stream = await asset.GetStreamAsync();
            if (size.Tile) return Bitmap.DecodeToWidth(stream, size.Width);
            using var original = new Bitmap(stream);
            return ScaleIcon(original, size.Width);
        })), game);

        try
        {
            return await load.Value.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (images.TryRemove(new(key, load)))
                logger.LogError(ex, "While loading game image for {GameName}", game.DisplayName);
            return null;
        }
    }

    // A single large reduction loses thin strokes on the 20–48 px game buttons.
    private static Bitmap ScaleIcon(Bitmap source, int width)
    {
        var size = source.PixelSize;
        var next = Math.Max(width, size.Width / 2);
        var height = Math.Max(1, (int)Math.Round(size.Height * (double)next / size.Width));
        var scaled = source.CreateScaledBitmap(new PixelSize(next, height));
        if (next == width) return scaled;
        using (scaled) return ScaleIcon(scaled, width);
    }

    /// <summary>
    /// Creates an IconValue from a Bitmap with fallback handling.
    /// </summary>
    /// <param name="bitmap">The bitmap to convert to an IconValue.</param>
    /// <param name="fallback">The fallback IconValue to use if bitmap is null.</param>
    /// <returns>An IconValue containing the bitmap or the fallback.</returns>
    public static IconValue CreateIconValueFromBitmap(Bitmap? bitmap, IconValue fallback)
    {
        if (bitmap != null)
            return new AvaloniaImage(bitmap);
        
        return fallback;
    }
}
