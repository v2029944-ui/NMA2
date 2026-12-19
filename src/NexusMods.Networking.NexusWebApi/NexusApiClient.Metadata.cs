using System.Text.Json.Serialization;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Paths;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Networking.NexusWebApi;

// Personal access is a REST credential. Resolve into the same entities the original
// GraphQL path uses, so existing library links survive a switch of login method.
public partial class NexusApiClient
{
    internal bool UsesPersonalKey => _factory is NexusSession { Kind: NexusLoginKind.Personal };

    public async Task<IReadOnlyDictionary<string, string[]>> GetVersionNotesAsync(GameDomain domain, ModId modId,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var url = new Uri($"{ClientConfig.LegacyApiEndpoint}/games/{Uri.EscapeDataString(domain.Value)}/mods/{modId.Value}/changelogs.json");
        var request = await _factory.Create(HttpMethod.Get, url).ConfigureAwait(false);
        var notes = (await SendAsync(request, ModRestContext.Default.Changelogs, token).ConfigureAwait(false)).Data;
        return notes ?? new Dictionary<string, string[]>(StringComparer.Ordinal);
    }

    internal async Task<EntityId> RefreshPersonalPage(IDb db, ITransaction tx, ModUid uid,
        GameDomain domain, CancellationToken token)
    {
        var path = $"{ClientConfig.LegacyApiEndpoint}/games/{Uri.EscapeDataString(domain.Value)}/mods/{uid.ModId.Value}";
        token.ThrowIfCancellationRequested();
        var infoRequest = await _factory.Create(HttpMethod.Get, new Uri(path + ".json"));
        var info = (await SendAsync(infoRequest, ModRestContext.Default.RestPage, token)).Data;
        if (info is null || info.Mod != uid.ModId.Value || info.Game != uid.GameId.Value ||
            !string.Equals(info.Domain, domain.Value, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(info.Name) || info.Updated <= 0 || info.Available == false)
            throw new InvalidDataException("Unavailable or inconsistent mod page");

        token.ThrowIfCancellationRequested();
        var listRequest = await _factory.Create(HttpMethod.Get, new Uri(path + "/files.json"));
        var files = (await SendAsync(listRequest, ModRestContext.Default.RestList, token)).Data?.Files
            ?? throw new InvalidDataException("Nexus did not return a file list");
        var seen = new HashSet<FileUid>();
        foreach (var file in files)
        {
            if (file == null || file.Id == 0 || file.Uploaded <= 0 || string.IsNullOrWhiteSpace(file.Name) ||
                !seen.Add(new FileUid(FileId.From(file.Id), uid.GameId)))
                throw new InvalidDataException("Invalid Nexus file list");
            var id = new FileUid(FileId.From(file.Id), uid.GameId);
            if (NexusModsFileMetadata.FindByUid(db, id).Any(x => x.ModPage.Uid != uid))
                throw new InvalidDataException("File linked to a different mod page");
        }
        token.ThrowIfCancellationRequested();

        var page = GraphQLResolver.Create(db, tx, NexusModsModPageMetadata.Uid, uid);
        page.Add(NexusModsModPageMetadata.Name, info.Name);
        page.Add(NexusModsModPageMetadata.GameDomain, domain);
        page.Add(NexusModsModPageMetadata.UpdatedAt, DateTimeOffset.FromUnixTimeSeconds(info.Updated));
        page.Add(NexusModsModPageMetadata.DataUpdatedAt, DateTimeOffset.UtcNow);
        if (Uri.TryCreate(info.Picture, UriKind.Absolute, out var image) && image.Scheme == "https" &&
            image.IsDefaultPort && image.UserInfo.Length == 0 &&
            (image.IdnHost == "nexusmods.com" || image.IdnHost.EndsWith(".nexusmods.com", StringComparison.OrdinalIgnoreCase)))
        {
            page.Add(NexusModsModPageMetadata.FullSizedPictureUri, image);
            page.Add(NexusModsModPageMetadata.ThumbnailUri, image);
        }

        foreach (var file in files)
        {
            var key = new FileUid(FileId.From(file.Id), uid.GameId);
            var target = GraphQLResolver.Create(db, tx, NexusModsFileMetadata.Uid, key);
            target.Add(NexusModsFileMetadata.ModPageId, page.Id);
            target.Add(NexusModsFileMetadata.Name, file.Name);
            target.Add(NexusModsFileMetadata.Version, file.Version ?? "");
            target.Add(NexusModsFileMetadata.UploadedAt, DateTimeOffset.FromUnixTimeSeconds(file.Uploaded));
            if (file.Bytes is > 0) target.Add(NexusModsFileMetadata.Size, Size.FromLong(file.Bytes.Value));
            target.Add(NexusModsFileMetadata.Unavailable, file.Category?.ToUpperInvariant() is
                "OLD_VERSION" or "OLD VERSION" or "ARCHIVED" or "DELETED" or "HIDDEN" or "REMOVED");
        }

        // Keep metadata needed for profiles or rollback even when an author takes a file down.
        var previous = NexusModsModPageMetadata.Load(db, page.Id);
        if (previous.IsValid())
            foreach (var old in previous.Files.Where(f => !seen.Contains(f.Uid)))
                tx.Add(old.Id, NexusModsFileMetadata.Unavailable, true);
        return page.Id;
    }
}

internal sealed record RestPage(
    [property: JsonPropertyName("mod_id")] uint Mod,
    [property: JsonPropertyName("game_id")] uint Game,
    [property: JsonPropertyName("domain_name")] string Domain,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("updated_timestamp")] long Updated,
    [property: JsonPropertyName("available")] bool? Available,
    [property: JsonPropertyName("picture_url")] string? Picture);

internal sealed record RestList([property: JsonPropertyName("files")] RestFile[]? Files);

internal sealed record RestFile(
    [property: JsonPropertyName("file_id")] uint Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("category_name")] string? Category,
    [property: JsonPropertyName("uploaded_timestamp")] long Uploaded,
    [property: JsonPropertyName("size_in_bytes")] long? Bytes);

[JsonSerializable(typeof(RestPage))]
[JsonSerializable(typeof(RestList))]
[JsonSerializable(typeof(Dictionary<string, string[]>), TypeInfoPropertyName = "Changelogs")]
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
internal partial class ModRestContext : JsonSerializerContext;
