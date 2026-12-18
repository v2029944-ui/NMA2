using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Hashing.xxHash3;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Library;
using NuGet.Versioning;

namespace NexusMods.App.UI.Workbench;

/// <summary>
/// Stable identity, optional display version, and a small local cover. Only explicit version
/// patterns are comparable. In particular a Nexus page number is never a version.
/// </summary>
public sealed partial record ModDetails(string Name, string Family, string Version, string? Anchor = null)
{
    public IReadOnlyList<Hash> Pictures { get; init; } = [];
    public Hash? Cover => Pictures.Count == 0 ? null : Pictures[0];
    public NuGetVersion? Number { get; } = ParseVersion(Version);

    private static NuGetVersion? ParseVersion(string version)
    {
        var value = version.Trim().TrimStart('v', 'V');
        return value.Length is > 0 and < 80 && NuGetVersion.TryParse(value, out var parsed) ? parsed : null;
    }

    public bool NewerThan(ModDetails other) =>
        other is not null && Family.Length > 0 && string.Equals(Family, other.Family, StringComparison.Ordinal) && Number is { } next && other.Number is { } current &&
        !next.IsPrerelease && VersionComparer.VersionRelease.Compare(next, current) > 0 &&
        string.Equals(Anchor, other.Anchor, StringComparison.Ordinal);

    // Nexus archive names end in a Unix timestamp. Keep both page ID and variant in the key.
    [GeneratedRegex(@"^(?<name>.+?)-(?<page>[1-9]\d{0,9})-(?:v)?(?<v>\d{1,6}(?:[-._]\d{1,6}){1,3})-(?:1|2)\d{9}(?: \(\d+\))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex NexusName();

    [GeneratedRegex(@"^(?<name>.+?)[ _.-]+(?:v(?:ersion)?[ _.-]*)?(?<v>\d{1,6}(?:[._]\d{1,6}){1,3}(?:-(?:alpha|beta|rc|preview)(?:[.-]?\d+)?)?)(?<variant>(?:[ _-]+[^\d.].*)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex VersionedName();

    [GeneratedRegex(@"(?:^|[ _.-])(?<part>(?:part[ _-]?\d+|\d+k|hd|sd|ru|en|rus|eng|lite|full|optional|redmod|legacy|x64|x86|gog|steam|русский|перевод))(?=$|[ _.-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex Variant();

    private static string Key(string value) => string.Join(' ', value.Normalize().ToUpperInvariant()
        .Split([' ', '_', '\t'], StringSplitOptions.RemoveEmptyEntries));

    private static string Variants(string value) => string.Join('/', Variant().Matches(value)
        .Select(match => Key(match.Groups["part"].Value)));

    internal static ModDetails FromName(string fileName)
    {
        var stem = Path.GetFileName(fileName);
        if (Path.GetExtension(stem).ToUpperInvariant() is ".ZIP" or ".7Z" or ".RAR") stem = Path.GetFileNameWithoutExtension(stem);
        var match = NexusName().Match(stem);
        var nexus = match.Success;
        if (!nexus) match = VersionedName().Match(stem);
        if (!match.Success) return new(stem, "", "");
        var name = (match.Groups["name"].Value + match.Groups["variant"].Value).Trim();
        var version = match.Groups["v"].Value.Replace('-', nexus ? '.' : '-').Replace('_', '.');
        var scope = nexus ? $"download/{match.Groups["page"].Value}" : "file";
        return new(name, $"{scope}/{Key(name)}", version);
    }

    public static uint? PageNumber(string file)
    {
        var match = NexusName().Match(Path.GetFileNameWithoutExtension(file));
        return match.Success && uint.TryParse(match.Groups["page"].Value, out var number) ? number : null;
    }

    // A manual download is linked only when the user selected the offered update and all
    // the available file metadata agrees. These checks identify a variant, not file integrity.
    internal static bool MatchesDownload(string path, long length, ulong page, string name, string version, long expectedSize)
    {
        var file = FromName(path);
        return length > 0 && length == expectedSize && file.Number is { } number &&
               string.Equals(file.Family, $"download/{page}/{Key(name)}", StringComparison.Ordinal) && number == ParseVersion(version);
    }

    internal static ModDetails FromPage(string pageKey, string pageName, string fileName, string version)
    {
        var suffix = version.Trim();
        var variant = fileName.Trim();
        if (suffix.Length > 0 && variant.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            var prefix = variant[..^suffix.Length];
            if (prefix.EndsWith(" v", StringComparison.OrdinalIgnoreCase)) prefix = prefix[..^1];
            if (prefix.Length > 0 && " -_".Contains(prefix[^1], StringComparison.Ordinal)) variant = prefix.TrimEnd(' ', '_', '-');
        }
        var title = pageName.Equals(variant, StringComparison.OrdinalIgnoreCase) || variant.Length == 0
            ? pageName : $"{pageName} · {variant}";
        return new(title, $"nexus/{pageKey}/{Key(variant)}", version);
    }

    private static string ReadString(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object) return "";
        foreach (var field in obj.EnumerateObject())
        {
            if (!key.Equals(field.Name, StringComparison.OrdinalIgnoreCase) || field.Value.ValueKind != JsonValueKind.String) continue;
            var value = field.Value.GetString()!.Trim();
            if (value.Length <= 160 && !value.Any(char.IsControl)) return value;
        }
        return "";
    }

    internal static ModDetails? Manifest(ReadOnlyMemory<byte> raw, string path, string archive)
    {
        if (raw.Span.StartsWith(Encoding.UTF8.Preamble)) raw = raw[Encoding.UTF8.Preamble.Length..];
        using var json = JsonDocument.Parse(raw, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            MaxDepth = 32,
        });
        var obj = json.RootElement;
        var id = ReadString(obj, "UniqueID");
        var name = ReadString(obj, "Name");
        var version = ReadString(obj, "Version");
        var flavour = Variants(FromName(archive).Name);
        if (id.Length > 0) return new(name.Length > 0 ? name : id, $"smapi/{Key(id)}/{flavour}", version);
        var parts = path.Replace('\\', '/').Split('/');
        if (parts.Length >= 3 && parts[^3].Equals("mods", StringComparison.OrdinalIgnoreCase) &&
            parts[^1].Equals("info.json", StringComparison.OrdinalIgnoreCase) && version.Length > 0)
            return new(name.Length > 0 ? name : parts[^2], $"redmod/{Key(parts[^2])}/{flavour}", version);
        return null;
    }

    public static Task<ModDetails> ReadAsync(LibraryFile.ReadOnly file, IFileStore store, CancellationToken token) =>
        ReadAsync(file, store, null, token);

    internal static async Task<ModDetails> ReadAsync(LibraryFile.ReadOnly file, IFileStore store, ModDetails? fallback, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(store);
        var fileName = file.FileName.ToString();
        fallback ??= FromName(fileName);
        var readers = file.Db.Connection.ServiceProvider.GetServices<IModManifestReader>().ToArray();
        if (!file.TryGetAsLibraryArchive(out var archive))
        {
            var reader = readers.FirstOrDefault(r => r.Accepts(file.FileName));
            return reader == null ? fallback with { Family = "" } :
                await FromGameManifestAsync(reader, file.Hash, fallback, token).ConfigureAwait(false) ?? fallback with { Family = "" };
        }
        var (pictures, manifestHashes, config, gameManifest, anchor, ambiguous) = InspectArchive(archive, readers, token);
        ModDetails? parsed = null;
        if (config.HasValue && !ambiguous &&
            await ModuleImageAsync(archive, store, config.Value, token).ConfigureAwait(false) is { } moduleImage)
            pictures.Add(-1, config.Value.Path, moduleImage);
        var images = pictures.ToArray();
        if (ambiguous || manifestHashes.Count > 8) return fallback with { Family = "", Pictures = images };
        foreach (var (hash, path) in manifestHashes)
        {
            try
            {
                var raw = await store.Load(hash, token).ConfigureAwait(false);
                var info = path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ?
                    Fomod(raw, fileName) : Manifest(raw, path, fileName);
                if (info == null) continue;
                // Multi-mod packages are not safely interchangeable with a single mod.
                if (parsed != null) return fallback with { Family = "", Pictures = images };
                parsed = info;
            }
            catch (Exception e) when (e is JsonException or XmlException or IOException or InvalidDataException or KeyNotFoundException)
            {
                return fallback with { Family = "", Pictures = images };
            }
        }
        if (parsed != null) return parsed with { Pictures = images };
        if (gameManifest is { } manifest)
        {
            var details = await FromGameManifestAsync(manifest.Reader, manifest.Hash, fallback, token).ConfigureAwait(false);
            return (details ?? fallback with { Family = "" }) with { Pictures = images };
        }
        // No manifest. Require the same file layout as well as a matching name before replacing or cleaning.
        return fallback with { Pictures = images, Anchor = anchor?.ToUpperInvariant(), Family = anchor == null ? "" : fallback.Family };
    }

    private static (ArchivePictures Pictures, List<(Hash Hash, string Path)> Manifests,
        (Hash Hash, string Path)? Config, (IModManifestReader Reader, Hash Hash)? Manifest, string? Anchor, bool Ambiguous)
        InspectArchive(LibraryArchive.ReadOnly archive, IModManifestReader[] readers, CancellationToken token)
    {
        (IModManifestReader Reader, Hash Hash)? gameManifest = null;
        var pictures = new ArchivePictures();
        var manifestHashes = new List<(Hash Hash, string Path)>();
        string? anchor = null;
        (Hash Hash, string Path)? config = null;
        bool ambiguous = false;
        foreach (var child in archive.Children)
        {
            token.ThrowIfCancellationRequested();
            var part = child.AsLibraryFile();
            var path = child.Path.ToString().Replace('\\', '/');
            var rank = ArchivePictures.Rank(path);
            if (rank < 100 && part.Size.Value is > 0 and <= 8388608)
                pictures.Add(rank, path, part.Hash);
            var name = Path.GetFileName(path);
            foreach (var reader in readers)
            {
                if (!reader.Accepts(child.Path)) continue;
                if (gameManifest.HasValue) ambiguous = true;
                gameManifest = (reader, part.Hash);
            }
            if (("/" + path).EndsWith("/fomod/ModuleConfig.xml", StringComparison.OrdinalIgnoreCase))
            {
                if (config.HasValue) ambiguous = true;
                if (part.Size.Value <= 524288) config = (part.Hash, path);
            }
            else if (name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) ||
                     name.Equals("info.json", StringComparison.OrdinalIgnoreCase) ||
                     ("/" + path).EndsWith("/fomod/info.xml", StringComparison.OrdinalIgnoreCase))
            {
                if (part.Size.Value <= 524288 && manifestHashes.Count < 9) manifestHashes.Add((part.Hash, path));
                else ambiguous = true;
            }
            // An additional screenshot must not change how older libraries match archives.
            else if (rank >= 7 && Path.GetExtension(path).ToUpperInvariant() is not (".TXT" or ".MD" or ".HTML" or ".PDF") &&
                     (anchor is null || StringComparer.OrdinalIgnoreCase.Compare(path, anchor) < 0))
                anchor = path;
        }

        return (pictures, manifestHashes, config, gameManifest, anchor, ambiguous);
    }

    private static async Task<ModDetails?> FromGameManifestAsync(IModManifestReader reader, Hash hash, ModDetails fallback, CancellationToken token)
    {
        try
        {
            var module = await reader.ReadAsync(hash, token).ConfigureAwait(false);
            if (module == null || module.Id.Length > 256 || module.Name.Length > 256 ||
                module.Id.Any(char.IsControl) || module.Name.Any(char.IsControl)) return null;
            var variant = Variants(fallback.Name);
            var family = $"module/{module.Game}/{module.Id.ToUpperInvariant()}/{variant}";
            // Authors sometimes ship several releases with the same embedded version.
            // Preserve the explicit release version and use the manifest for unlabelled files.
            return new ModDetails(module.Name, family, fallback.Number == null ? module.Version : fallback.Version);
        }
        catch (Exception e) when (e is JsonException or XmlException or IOException or InvalidDataException or
                                     ArgumentException or FormatException or OverflowException or KeyNotFoundException)
        {
            return null;
        }
    }
}
