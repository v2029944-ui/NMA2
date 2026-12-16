using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using SkiaSharp;

namespace NexusMods.App.UI.Workbench;

/// <summary>Small covers shared by the three mod lists. A personal cover never changes a package.</summary>
internal sealed partial class ModArtwork
{
    private const int Limit = PreviewImage.MaxBytes;
    private readonly IServiceProvider _services;
    private readonly IFileStore _store;
    private readonly string _covers;
    private readonly Subject<string> _changed = new();
    private readonly Dictionary<string, WeakReference<Bitmap>> _cache = [];
    private readonly SemaphoreSlim _readers = new(4);
    private static readonly ConditionalWeakTable<IConnection, ModArtwork> Instances = new();

    public static ModArtwork For(IServiceProvider services) =>
        services.GetService<ModArtwork>() ?? Instances.GetValue(services.GetRequiredService<IConnection>(), _ => new ModArtwork(services));

    internal ModArtwork(IServiceProvider services, string? covers = null, HttpClient? client = null)
    {
        _services = services;
        _store = services.GetRequiredService<IFileStore>();
        _covers = covers ?? services.GetRequiredService<IFileSystem>()
            .GetKnownPath(NmaPaths.SelectBase(KnownPath.LocalApplicationDataDirectory)).Combine("NMA2/Covers").ToString();
        _nexus = new NexusPictures(Path.Combine(_covers, "Nexus"), client);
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
        Directory.CreateDirectory(_covers);
        var destination = CoverPath(info);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, normalized, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: true);
            Invalidate(info);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private string CoverPath(ModDetails info) => Path.Combine(_covers, Key(info) + ".png");

    public bool HasPersonalCover(ModDetails info) => File.Exists(CoverPath(info));

    public void Reset(ModDetails info)
    {
        if (HasPersonalCover(info)) File.Delete(CoverPath(info));
        Invalidate(info);
    }

    private void Invalidate(ModDetails info)
    {
        var key = Key(info);
        lock (_cache)
            foreach (var entry in _cache.Keys.Where(k => k.StartsWith(key, StringComparison.Ordinal)).ToArray())
                _cache.Remove(entry);
        _changed.OnNext(key);
    }

    public async Task<Bitmap> LoadAsync(ModDetails info, EntityId? page, CancellationToken token, ModRelease? file = null)
    {
        token.ThrowIfCancellationRequested();
        var picture = PagePicture(page);
        var cacheKey = $"{Key(info)}/{file?.Key}/{info.Cover}/{page}/{picture?.Small}/{picture?.Full}";
        lock (_cache)
            if (_cache.TryGetValue(cacheKey, out var prev) && prev.TryGetTarget(out var cached)) return cached;
        await _readers.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await foreach (var source in SourcesAsync(info, picture, file, token))
            {
                token.ThrowIfCancellationRequested();
                Bitmap? image;
                try { image = await TileAsync(info, source, token).ConfigureAwait(false); }
                catch (Exception ex) when (Unreadable(ex) || ex is OperationCanceledException && !token.IsCancellationRequested)
                {
                    continue;
                }
                if (image == null) continue;
                token.ThrowIfCancellationRequested();
                lock (_cache)
                {
                    if (_cache.Count > 512)
                        foreach (var dead in _cache.Where(p => !p.Value.TryGetTarget(out _)).Select(p => p.Key).ToArray()) _cache.Remove(dead);
                    _cache[cacheKey] = new WeakReference<Bitmap>(image);
                }
                return image;
            }
            return FromBytes(Initials(info.Name));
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

    private static byte[] Initials(string name)
    {
        var code = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        var hue = new[] { 252, 204, 174, 334, 26, 277 }[code[0] % 6];
        using var tile = new SKBitmap(160, 90);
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
        var words = name.Split([' ', '-', '_', '.'], StringSplitOptions.RemoveEmptyEntries);
        var initials = string.Concat(words.Take(2).Select(word => System.Globalization.StringInfo.GetNextTextElement(word))).ToUpperInvariant();
        using var face = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold);
        using var font = new SKFont(face, 40);
        canvas.DrawText(initials.Length > 0 ? initials : "M", 74, 59, SKTextAlign.Center, font, paint);
        using var result = tile.Encode(SKEncodedImageFormat.Png, 100);
        return result.ToArray();
    }
}
