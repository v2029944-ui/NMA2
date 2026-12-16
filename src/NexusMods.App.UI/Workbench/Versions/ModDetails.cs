using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using NexusMods.Hashing.xxHash3;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Library;
using NuGet.Versioning;

namespace NexusMods.App.UI.Workbench;

/// <summary>
/// Stable identity, optional display version, and a small local cover. Only explicit version
/// patterns are comparable. In particular a Nexus page number is never a version.
/// </summary>
internal sealed partial record ModDetails(string Name, string Family, string Version, Hash? Cover = null, string? Anchor = null)
{
    public NuGetVersion? Number { get; } = ParseVersion(Version);

    private static NuGetVersion? ParseVersion(string version)
    {
        var value = version.Trim().TrimStart('v', 'V');
        return value.Length is > 0 and < 80 && NuGetVersion.TryParse(value, out var parsed) ? parsed : null;
    }

    public bool NewerThan(ModDetails other) =>
        Family.Length > 0 && Family == other.Family && Number is { } next && other.Number is { } current &&
        !next.IsPrerelease && VersionComparer.VersionRelease.Compare(next, current) > 0 &&
        (Anchor is null && other.Anchor is null || Anchor is not null && Anchor == other.Anchor);

    // Nexus archive names end in a Unix timestamp. Keep both page ID and variant in the key.
    [GeneratedRegex(@"^(?<name>.+?)-(?<page>[1-9]\d{0,9})-(?:v)?(?<v>\d{1,6}(?:[-._]\d{1,6}){1,3})-(?:1|2)\d{9}(?: \(\d+\))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex NexusName();

    [GeneratedRegex(@"^(?<name>.+?)[ _.-]+(?:v(?:ersion)?[ _.-]*)?(?<v>\d{1,6}(?:[._]\d{1,6}){1,3}(?:-(?:alpha|beta|rc|preview)(?:[.-]?\d+)?)?)(?<variant>(?:[ _-]+[^\d.].*)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex VersionedName();

    [GeneratedRegex(@"(?:^|[ _.-])(?<part>(?:part[ _-]?\d+|\d+k|hd|sd|ru|en|rus|eng|lite|full|optional|redmod|legacy|x64|x86|gog|steam|русский|перевод))(?=$|[ _.-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Variant();

    private static string Key(string value) => string.Join(' ', value.Normalize().ToUpperInvariant()
        .Split([' ', '_', '\t'], StringSplitOptions.RemoveEmptyEntries));

    private static string Variants(string value) => string.Join('/', Variant().Matches(value)
        .Select(match => Key(match.Groups["part"].Value)));

    internal static ModDetails FromName(string fileName)
    {
        var stem = Path.GetFileName(fileName);
        if (Path.GetExtension(stem).ToLowerInvariant() is ".zip" or ".7z" or ".rar") stem = Path.GetFileNameWithoutExtension(stem);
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
               file.Family == $"download/{page}/{Key(name)}" && number == ParseVersion(version);
    }

    internal static ModDetails FromPage(string pageKey, string pageName, string fileName, string version)
    {
        var suffix = version.Trim();
        var variant = fileName.Trim();
        if (suffix.Length > 0 && variant.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            var prefix = variant[..^suffix.Length];
            if (prefix.EndsWith(" v", StringComparison.OrdinalIgnoreCase)) prefix = prefix[..^1];
            if (prefix.Length > 0 && " -_".Contains(prefix[^1])) variant = prefix.TrimEnd(' ', '_', '-');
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
            CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, MaxDepth = 32,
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

    private static int CoverPriority(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".webp")) return 100;
        return Path.GetFileNameWithoutExtension(path).ToLowerInvariant() switch
        {
            "preview" => 0, "cover" => 1, "thumbnail" => 2, "screenshot" => 3, "banner" => 4,
            "logo" => 5, "icon" => 6, "превью" => 0, "обложка" => 1, _ => 100,
        };
    }

    public static async Task<ModDetails> ReadAsync(LibraryFile.ReadOnly file, IFileStore store, CancellationToken token)
    {
        var fileName = file.FileName.ToString();
        var fallback = FromName(fileName);
        if (!file.TryGetAsLibraryArchive(out var archive)) return fallback with { Family = "" };
        var bestRank = 100;
        Hash? cover = null;
        var manifestHashes = new List<(Hash Hash, string Path)>();
        string? anchor = null;
        (Hash Hash, string Path)? config = null;
        bool ambiguous = false;
        foreach (var child in archive.Children)
        {
            token.ThrowIfCancellationRequested();
            var part = child.AsLibraryFile();
            var path = child.Path.ToString().Replace('\\', '/');
            var rank = CoverPriority(path);
            if (rank < bestRank && part.Size.Value is > 0 and <= 8388608)
            {
                cover = part.Hash;
                bestRank = rank;
            }
            var name = Path.GetFileName(path);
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
            else if (rank == 100 && Path.GetExtension(path).ToLowerInvariant() is not (".txt" or ".md" or ".html" or ".pdf") &&
                     (anchor is null || StringComparer.OrdinalIgnoreCase.Compare(path, anchor) < 0))
                anchor = path;
        }

        ModDetails? parsed = null;
        if (config.HasValue && !ambiguous)
            cover = await ModuleImageAsync(archive, store, config.Value, token).ConfigureAwait(false) ?? cover;
        if (ambiguous || manifestHashes.Count > 8) return fallback with { Family = "", Cover = cover };
        foreach (var (hash, path) in manifestHashes)
        {
            try
            {
                var raw = await store.Load(hash, token).ConfigureAwait(false);
                var info = path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ?
                    Fomod(raw, fileName) : Manifest(raw, path, fileName);
                if (info == null) continue;
                // Multi-mod packages are not safely interchangeable with a single mod.
                if (parsed != null) return fallback with { Family = "", Cover = cover };
                parsed = info;
            }
            catch (Exception e) when (e is JsonException or XmlException or IOException or InvalidDataException or KeyNotFoundException)
            {
                return fallback with { Family = "", Cover = cover };
            }
        }
        if (parsed != null) return parsed with { Cover = cover };
        // No manifest. Require the same file layout as well as a matching name before replacing or cleaning.
        return fallback with { Cover = cover, Anchor = anchor?.ToUpperInvariant(), Family = anchor == null ? "" : fallback.Family };
    }
}
