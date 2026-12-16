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
internal sealed class ModArtwork
{
    private const int Limit = 8 * 1024 * 1024;
    private readonly IServiceProvider _services;
    private readonly IFileStore _store;
    private readonly string _covers;
    private readonly Subject<string> _changed = new();
    private readonly Dictionary<string, WeakReference<Bitmap>> _cache = [];
    private readonly SemaphoreSlim _readers = new(4);
    private static readonly ConditionalWeakTable<IConnection, ModArtwork> Instances = new();

    public static ModArtwork For(IServiceProvider services) =>
        Instances.GetValue(services.GetRequiredService<IConnection>(), _ => new ModArtwork(services));

    private ModArtwork(IServiceProvider services)
    {
        _services = services;
        _store = services.GetRequiredService<IFileStore>();
        _covers = services.GetRequiredService<IFileSystem>()
            .GetKnownPath(NmaPaths.SelectBase(KnownPath.LocalApplicationDataDirectory)).Combine("NMA2/Covers").ToString();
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
        using var data = new MemoryStream();
        var buffer = new byte[65536];
        while (await source.ReadAsync(buffer, token).ConfigureAwait(false) is var n && n != 0)
        {
            if (data.Length + n > Limit) throw new InvalidDataException();
            data.Write(buffer, 0, n);
        }
        var thumb = Thumbnail(data.ToArray());
        Directory.CreateDirectory(_covers);
        var key = Key(info);
        var destination = Path.Combine(_covers, key + ".png");
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, thumb, token).ConfigureAwait(false);
            File.Move(temp, destination, overwrite: true);
            lock (_cache)
                foreach (var entry in _cache.Keys.Where(k => k.StartsWith(key, StringComparison.Ordinal)).ToArray())
                    _cache.Remove(entry);
            _changed.OnNext(key);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public async Task<Bitmap> LoadAsync(ModDetails info, EntityId? page, CancellationToken token)
    {
        var key = Key(info);
        var cacheKey = $"{key}/{info.Cover}/{page}";
        lock (_cache)
            if (_cache.TryGetValue(cacheKey, out var prev) && prev.TryGetTarget(out var cached)) return cached;
        await _readers.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var local = Path.Combine(_covers, key + ".png");
            Bitmap? image = null;
            if (File.Exists(local) && new FileInfo(local).Length <= Limit)
            {
                try { image = FromBytes(Thumbnail(await File.ReadAllBytesAsync(local, token).ConfigureAwait(false))); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
            }
            if (image == null && page is { } pageId)
            {
                var article = await ImagePipelines.GetModPageThumbnailPipeline(_services).LoadResourceAsync(pageId, token);
                if (article.Data != ImagePipelines.ModPageThumbnailFallback) image = article.Data;
            }
            if (image == null && info.Cover is { } hash)
                image = FromBytes(Thumbnail(await _store.Load(hash, token).ConfigureAwait(false)));
            image ??= FromBytes(Initials(info.Name));
            lock (_cache)
            {
                if (_cache.Count > 512)
                    foreach (var dead in _cache.Where(p => !p.Value.TryGetTarget(out _)).Select(p => p.Key).ToArray()) _cache.Remove(dead);
                _cache[cacheKey] = new WeakReference<Bitmap>(image);
            }
            return image;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception)
        {
            // A missing image must not prevent an update, or hide the rest of the list.
            return FromBytes(Initials(info.Name));
        }
        finally { _readers.Release(); }
    }

    private static Bitmap FromBytes(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return new Bitmap(stream);
    }

    internal static byte[] Thumbnail(byte[] bytes, bool square = false)
    {
        if (bytes.Length is 0 or > Limit) throw new InvalidDataException();
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException();
        var size = codec.Info;
        if (codec.EncodedFormat is not (SKEncodedImageFormat.Webp or SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg) ||
            size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 20_000_000)
            throw new InvalidDataException();
        using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException();
        using var image = SKImage.FromBitmap(bitmap);
        var width = square ? 144 : 256;
        using var tile = new SKBitmap(width, 144);
        using var canvas = new SKCanvas(tile);
        canvas.Clear(SKColors.Transparent);
        var scale = Math.Max((float)width / size.Width, 144f / size.Height);
        var x = (width - size.Width * scale) / 2;
        var y = (144 - size.Height * scale) / 2;
        canvas.DrawImage(image, new SKRect(x, y, width - x, 144 - y), new SKSamplingOptions(SKFilterMode.Linear));
        using var result = tile.Encode(SKEncodedImageFormat.Png, 100);
        return result.ToArray();
    }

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
