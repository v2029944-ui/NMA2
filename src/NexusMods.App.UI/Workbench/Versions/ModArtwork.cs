using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.FileStore;
using SkiaSharp;
using NexusMods.Features.Updates;

namespace NexusMods.App.UI.Workbench;

/// <summary>Small covers shared by the three mod lists. A personal cover never changes a package.</summary>
internal sealed partial class ModArtwork
{
    private const int Limit = PreviewImage.MaxBytes;
    private readonly IServiceProvider _services;
    private readonly IFileStore _store;
    private readonly AbsolutePath _covers;
    private readonly Subject<string> _changed = new();
    private readonly Lock _cacheLock = new();
    private readonly OrderedDictionary<CoverKey, Bitmap> _localCovers = [];
    private readonly OrderedDictionary<CoverKey, WeakReference<Bitmap>> _pageCovers = [];
    private readonly SemaphoreSlim[] _loads = Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private long _revision;
    private readonly OrderedDictionary<(string Letters, int Hue), Bitmap> _tiles = [];
    private readonly SemaphoreSlim _readers = new(4);
    public static ModArtwork For(IServiceProvider services) => services.GetRequiredService<ModArtwork>();

    internal ModArtwork(IServiceProvider services, string? covers = null, HttpClient? client = null)
    {
        _services = services;
        _store = services.GetRequiredService<IFileStore>();
        var fs = services.GetRequiredService<IFileSystem>();
        _covers = covers == null
            ? fs.GetKnownPath(NmaPaths.SelectBase(KnownPath.LocalApplicationDataDirectory)).Combine("NMA2/Covers")
            : fs.FromUnsanitizedFullPath(covers);
        _nexus = new NexusPictures(_covers.Combine("Nexus"), client, services.GetRequiredService<MissingPictures>());
    }

    private static string Key(ModDetails info)
    {
        var text = info.Family.Length == 0 ? $"name/{info.Name}" : $"{info.Family}/{info.Anchor}";
        // Nexus Mods presents all file variants on a single page with one image.
        if (info.Family.StartsWith("nexus/", StringComparison.Ordinal))
            text = "nexus/" + info.Family.Split('/')[1];
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    internal IObservable<Bitmap> Observe(ModDetails info, EntityId? page)
    {
        var key = Key(info);
        return _changed.Where(value => value == key).StartWith(key)
            .Select(_ => Observable.FromAsync(token => Task.Run(() => LoadAsync(info, page, token), token))).Switch();
    }

    public async Task SaveAsync(ModDetails info, Stream source, CancellationToken token)
    {
        var bytes = await PreviewImage.ReadAsync(source, token).ConfigureAwait(false);
        var normalized = PreviewImage.Render(bytes);
        await LocalFiles.ReplaceAsync(CoverPath(info), normalized, token).ConfigureAwait(false);
        Invalidate(info);
    }

    private AbsolutePath CoverPath(ModDetails info) => _covers.Combine(Key(info) + ".png");

    public bool HasPersonalCover(ModDetails info) => CoverPath(info).FileExists;

    public void Reset(ModDetails info)
    {
        var path = CoverPath(info);
        if (path.FileExists) path.Delete();
        Invalidate(info);
    }

    private readonly record struct CoverKey(string Owner, string Pictures, EntityId? Page, ModPicture? Source, ulong? File);

    private void Invalidate(ModDetails info)
    {
        var key = Key(info);
        lock (_cacheLock)
        {
            _revision++;
            foreach (var entry in _localCovers.Keys.Where(k => string.Equals(k.Owner, key, StringComparison.Ordinal)).ToArray())
                _localCovers.Remove(entry);
            foreach (var entry in _pageCovers.Keys.Where(k => string.Equals(k.Owner, key, StringComparison.Ordinal)).ToArray())
                _pageCovers.Remove(entry);
        }
        _changed.OnNext(key);
    }

    public async Task<Bitmap> LoadAsync(ModDetails info, EntityId? page, CancellationToken token, ModRelease? file = null)
    {
        token.ThrowIfCancellationRequested();
        var picture = PagePicture(page);
        // A broken first picture can fall through to any later entry. Local rows and
        // their version cards can share a tile when the entire ordered album matches.
        var key = new CoverKey(Key(info), string.Join(',', info.Pictures), page, picture, file?.PageId is null ? null : file.Key);
        var gate = _loads[(int)((uint)key.GetHashCode() % (uint)_loads.Length)];
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // A save or reset can race a slow disk or network read. Never publish its stale result.
            while (true)
            {
                token.ThrowIfCancellationRequested();
                long revision;
                lock (_cacheLock)
                {
                    if (_localCovers.TryGetValue(key, out var local)) return local;
                    if (_pageCovers.TryGetValue(key, out var prev) && prev.TryGetTarget(out var cached)) return cached;
                    revision = _revision;
                }
                var image = await ReadCoverAsync(info, picture, file, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                lock (_cacheLock)
                {
                    if (_revision != revision) continue;
                    if (image == null) return Initials(info.Name);
                    if (page is null && file?.PageId is null)
                    {
                        // At most 64 local 256×144 thumbnails (9 MiB of pixels). An evicted
                        // bitmap may still be displayed, so the cache only drops its reference.
                        if (_localCovers.Count >= 64) _localCovers.RemoveAt(0);
                        _localCovers[key] = image;
                    }
                    else
                    {
                        if (_pageCovers.Count >= 512) _pageCovers.RemoveAt(0);
                        _pageCovers[key] = new WeakReference<Bitmap>(image);
                    }
                    return image;
                }
            }
        }
        finally { gate.Release(); }
    }

    private async Task<Bitmap?> ReadCoverAsync(ModDetails info, ModPicture? picture, ModRelease? file, CancellationToken token)
    {
        await _readers.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await foreach (var source in SourcesAsync(info, picture, file, token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (await TileAsync(info, source, token).ConfigureAwait(false) is { } image) return image;
                }
                catch (Exception ex) when (Unreadable(ex) || ex is OperationCanceledException && !token.IsCancellationRequested)
                {
                    // Continue to the archive or generated initials if this particular source failed.
                }
            }
            return null;
        }
        finally { _readers.Release(); }
    }

    private static Bitmap FromBytes(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return new Bitmap(stream);
    }

    internal static byte[] Thumbnail(byte[] bytes, bool square = false) =>
        PreviewImage.Render(bytes, thumbnail: true, square: square);

    private Bitmap Initials(string name)
    {
        var code = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        var hue = new[] { 252, 204, 174, 334, 26, 277 }[code[0] % 6];
        var words = name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries);
        var initials = string.Concat(words.Take(2).Select(word => System.Globalization.StringInfo.GetNextTextElement(word))).ToUpperInvariant();
        var key = (initials, hue);
        // Only cache the rendered tile. Each request still checks for a real cover first.
        lock (_tiles)
        {
            if (_tiles.TryGetValue(key, out var cached)) return cached;
            var result = DrawTile(initials, hue);
            // 64 tiles hold about 3.5 MiB of pixels. Visible rows may still own evicted tiles.
            if (_tiles.Count >= 64) _tiles.RemoveAt(0);
            _tiles.Add(key, result);
            return result;
        }
    }

    private static Bitmap DrawTile(string initials, int hue)
    {
        using var tile = new SKBitmap(160, 90, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(tile);
        using var gradient = SKShader.CreateLinearGradient(new SKPoint(5, 0), new SKPoint(150, 85),
            [SKColor.FromHsl(hue, 46, 38), SKColor.FromHsl(hue, 51, 15)], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = gradient, IsAntialias = true };
        canvas.DrawPaint(paint);
        paint.Shader = null;
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = 1.5f;
        paint.Color = SKColor.FromHsl(hue, 68, 76, 70);
        for (var i = 0; i < 6; ++i) canvas.DrawCircle(143, 103, i * 10 + 17, paint);
        paint.Style = SKPaintStyle.Fill;
        paint.Color = SKColor.FromHsl(hue, 75, 91);
        using var face = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold);
        using var font = new SKFont(face, 40);
        canvas.DrawText(initials.Length > 0 ? initials : "M", 74, 59, SKTextAlign.Center, font, paint);
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, tile.GetPixels(),
            new PixelSize(tile.Width, tile.Height), new Vector(96, 96), tile.RowBytes);
    }
}
