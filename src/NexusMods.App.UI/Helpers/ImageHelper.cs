using System.Reactive;
using System.Reactive.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;
using NexusMods.Sdk.Games;
using NexusMods.UI.Sdk.Icons;
using ReactiveUI;

namespace NexusMods.App.UI.Helpers;

/// <summary>
/// Shared utility for loading game images and creating IconValues.
/// </summary>
public static partial class ImageHelper
{
    [LoggerMessage(Level = LogLevel.Error, Message = "While loading game image for {GameName}")]
    private static partial void LogArtworkFailure(ILogger logger, Exception error, string gameName);

    // Bundled artwork is immutable. Profiles and tabs sharing a game can reuse the
    // same bitmap. A game leaving the registry must not be kept alive by this cache.
    private static readonly ConditionalWeakTable<IGameData, Dictionary<(int Width, bool Tile), ArtworkRequest>> Artwork = new();

    private sealed class ArtworkRequest
    {
        private Bitmap? _ready;
        public Bitmap? Ready => Volatile.Read(ref _ready);
        public Task<Bitmap> Load { get; }

        public ArtworkRequest(IGameData game, int width, bool tile)
        {
            Load = Task.Run(async () =>
            {
                var bitmap = await DecodeAsync(game, width, tile).ConfigureAwait(false);
                Volatile.Write(ref _ready, bitmap);
                return bitmap;
            });
        }
    }

    private static int CardWidth(bool tile) => (int)(tile ? ImageSizes.GameTile : ImageSizes.GameThumbnail).Width;

    // The first layout can use a warm image without starting a read or waiting for one.
    internal static Bitmap? CachedCardImage(IGameData? game, bool tile)
    {
        if (game == null || !Artwork.TryGetValue(game, out var images)) return null;
        lock (images) return images.GetValueOrDefault((CardWidth(tile), tile))?.Ready;
    }

    internal static IObservable<Unit> ObserveCardImage(IObservable<IGameData?> games, bool tile, ILogger logger)
    {
        var width = CardWidth(tile);
        return games
            .DistinctUntilChanged<IGameData?>(ReferenceEqualityComparer.Instance)
            .Select(game =>
            {
                if (game == null || CachedCardImage(game, tile) != null) return Observable.Return(Unit.Default);

                // Only the card's wait is cancelled. Another card can still own the same decode.
                return Observable.FromAsync(token =>
                    {
                        var load = tile ? LoadGameTileAsync(game, width, logger) : LoadGameIconAsync(game, width, logger);
                        return load.AsTask().WaitAsync(token);
                    })
                    .ObserveOn(RxApp.MainThreadScheduler)
                    .Select(_ => Unit.Default)
                    .StartWith(Unit.Default);
            })
            .Switch();
    }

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
        ArtworkRequest request;
        lock (images)
        {
            if (!images.TryGetValue(key, out request!))
            {
                request = new ArtworkRequest(game, width, tile);
                images.Add(key, request);
            }
        }

        try
        {
            return await request.Load.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (images)
            {
                if (images.GetValueOrDefault(key) != request) return null;
                images.Remove(key);
            }
            if (logger.IsEnabled(LogLevel.Error)) LogArtworkFailure(logger, ex, game.DisplayName);
            return null;
        }
    }

    private static async Task<Bitmap> DecodeAsync(IGameData source, int width, bool tile)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        var asset = tile ? source.TileImage : source.IconImage;
        var stream = await asset.GetStreamAsync().ConfigureAwait(false);
        await using var cleanup = stream.ConfigureAwait(false);
        if (tile) return Bitmap.DecodeToWidth(stream, width);
        using var original = new Bitmap(stream);
        return ScaleIcon(original, width);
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
