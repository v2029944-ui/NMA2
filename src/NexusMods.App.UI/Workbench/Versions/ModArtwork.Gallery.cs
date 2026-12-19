using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Features.Updates;

namespace NexusMods.App.UI.Workbench;

internal enum PictureKind { Personal, Nexus, Archive }

internal sealed record ModPicture(PictureKind Kind, Hash? Entry = null, EntityId? Page = null,
    Uri? Full = null, Uri? Small = null);

internal sealed partial class ModArtwork
{
    private readonly NexusPictures _nexus;

    private ModPicture? PagePicture(EntityId? pageId)
    {
        if (pageId is not { } id) return null;
        var mod = NexusModsModPageMetadata.Load(_services.GetRequiredService<IConnection>().Db, id);
        if (!mod.IsValid()) return null;
        var full = mod.FullSizedPictureUri.HasValue ? mod.FullSizedPictureUri.Value : null;
        var small = mod.ThumbnailUri.HasValue ? mod.ThumbnailUri.Value : null;
        if (!NexusPictures.Allowed(full)) full = null;
        if (!NexusPictures.Allowed(small)) small = null;
        return full == null && small == null ? null : new ModPicture(PictureKind.Nexus, Page: id, Full: full, Small: small);
    }

    internal async Task<List<ModPicture>> GalleryAsync(ModRelease file, CancellationToken token)
    {
        var pictures = new List<ModPicture>();
        await foreach (var picture in SourcesAsync(file.Info, PagePicture(file.PageId), file, token))
            pictures.Add(picture);
        return pictures;
    }

    private async IAsyncEnumerable<ModPicture> SourcesAsync(ModDetails info, ModPicture? page, ModRelease? file,
        [EnumeratorCancellation] CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (HasPersonalCover(info)) yield return new ModPicture(PictureKind.Personal);
        if (page != null) yield return page;
        var entries = info.Pictures;
        // Only inspect a native Nexus archive if the page cover failed or the user
        // asked for the whole gallery. Normal thumbnail loads finish before this point.
        if (file is { PageId: not null, Linked: null } && entries.Count == 0)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                var db = _services.GetRequiredService<IConnection>().Db;
                var archive = LibraryFile.Load(db, file.Id);
                if (archive.IsValid())
                {
                    var embedded = await _services.GetRequiredService<IUpdateCatalog>().ReadDetailsAsync(archive, token).ConfigureAwait(false);
                    entries = embedded.Pictures;
                }
            }
            catch (Exception ex) when (Unreadable(ex)) { }
        }
        foreach (var hash in entries) yield return new ModPicture(PictureKind.Archive, hash);
    }

    internal static void SkipIdenticalEntries(List<ModPicture> gallery, byte[] personalCover)
    {
        // A custom PNG saved from the gallery can be byte-identical to its archive entry.
        var hash = personalCover.xxHash3();
        gallery.RemoveAll(item => item.Entry == hash);
    }

    private static bool Unreadable(Exception ex) => ex is IOException or UnauthorizedAccessException
        or InvalidDataException or KeyNotFoundException or ArgumentException or HttpRequestException;

    private async Task<byte[]?> LocalAsync(ModDetails info, ModPicture picture, CancellationToken token)
    {
        if (picture.Entry is { } hash) return await _store.Load(hash, token).ConfigureAwait(false);
        if (picture.Kind != PictureKind.Personal) return null;
        var file = CoverPath(info);
        if (!file.FileExists || file.FileInfo.Size.Value is 0 or > Limit) return null;
        var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        await using var cleanup = stream.ConfigureAwait(false);
        return await PreviewImage.ReadAsync(stream, token).ConfigureAwait(false);
    }

    private async Task<Bitmap?> SmallAsync(ModPicture picture, CancellationToken token)
    {
        if (picture.Small == null || picture.Page is not { } page) return null;
        var metadata = NexusModsModPageMetadata.Load(_services.GetRequiredService<IConnection>().Db, page);
        if (!metadata.IsValid() || !metadata.Contains(NexusModsModPageMetadata.ThumbnailResource)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var loaded = await ImagePipelines.GetModPageThumbnailPipeline(_services)
            .LoadResourceAsync(page, timeout.Token).ConfigureAwait(false);
        return loaded.Data == ImagePipelines.ModPageThumbnailFallback ? null : loaded.Data;
    }

    internal async Task<byte[]?> OpenAsync(ModDetails info, ModPicture picture, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (picture.Kind != PictureKind.Nexus)
            {
                var bytes = await LocalAsync(info, picture, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return bytes == null ? null : PreviewImage.Render(bytes);
            }
            if ((picture.Full ?? picture.Small) is { } address &&
                await _nexus.GetAsync(address, token).ConfigureAwait(false) is { } image) return image;
            if (picture.Full != null && picture.Small != null && picture.Small != picture.Full &&
                await _nexus.GetAsync(picture.Small, token).ConfigureAwait(false) is { } smaller) return smaller;
            // The original manager may already have the small tile in its database.
            if (await SmallAsync(picture, token).ConfigureAwait(false) is not { } tile) return null;
            using var encoded = new MemoryStream();
            tile.Save(encoded);
            return encoded.ToArray();
        }
        catch (Exception ex) when (Unreadable(ex) || ex is OperationCanceledException && !token.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<Bitmap?> TileAsync(ModDetails info, ModPicture picture, CancellationToken token)
    {
        if (picture.Kind == PictureKind.Nexus)
        {
            // REST exposes one URL for both sizes. GraphQL can provide a separate small
            // image. In the latter case fetch the larger one only when the user opens it.
            if (picture.Full != null && picture.Small != null && picture.Full != picture.Small &&
                await _nexus.GetAsync(picture.Full, token, cachedOnly: true).ConfigureAwait(false) is { } large)
                return FromBytes(Thumbnail(large));
            if ((picture.Small ?? picture.Full) is { } uri &&
                await _nexus.GetAsync(uri, token).ConfigureAwait(false) is { } bytes)
                return FromBytes(Thumbnail(bytes));
            return await SmallAsync(picture, token).ConfigureAwait(false);
        }
        var data = await LocalAsync(info, picture, token).ConfigureAwait(false);
        return data == null ? null : FromBytes(Thumbnail(data));
    }
}
