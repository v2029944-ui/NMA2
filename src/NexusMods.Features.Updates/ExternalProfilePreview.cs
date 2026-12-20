using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NexusMods.Features.Updates;

/// <summary>Read-only adapters for a standard MO2 instance and a Vortex deployment manifest.
/// No access to the NMA2 connection, games, account or installers.</summary>
internal sealed class ExternalProfilePreview
{
    internal enum Evidence { Identifiers, Ambiguous, Missing, Unsupported, Decide, Separator, Overwrite, Deployed, Merged }

    internal sealed record Row(string Profile, string Name, bool? Enabled, int Position, Evidence Status, string Detail);

    private const int MaxRows = 20_000;
    private const int MaxFiles = 50_000;
    private const long MaxBytes = 48 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly Dictionary<string, (long Size, long Time, byte[] Digest)> _sources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> _cache = new(StringComparer.Ordinal);
    private readonly List<Row> _rows = [];
    private readonly Dictionary<string, (long Size, long Time)> _archives = new(StringComparer.Ordinal);
    private long _bytes;

    internal static Row[] Inspect(string path, bool vortex, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var root = vortex ? Path.GetDirectoryName(path) : path;
        if (root == null || !Path.IsPathFullyQualified(root) ||
            (OperatingSystem.IsWindows() && root.StartsWith(@"\\", StringComparison.Ordinal)))
            throw new InvalidDataException("Choose a local source.");
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            CheckEntry(dir);

        var reader = new ExternalProfilePreview();
        if (vortex) reader.ReadVortex(path, token);
        else reader.ReadOrganizer(path, token);
        token.ThrowIfCancellationRequested();
        reader.Recheck(token);
        return reader._rows.ToArray();
    }

    private static void CheckEntry(FileSystemInfo item)
    {
        item.Refresh();
        if (!item.Exists || item.Attributes.HasFlag(FileAttributes.ReparsePoint) || item.LinkTarget != null)
            throw new IOException("Missing or redirected source.");
    }

    private static bool Leaf(string name) =>
        name.Length is > 0 and < 256 && name is not ("." or "..") && name.IndexOfAny(['/', '\\', ':']) < 0 &&
        !name.Any(char.IsControl) && !name.EndsWith(' ') && !name.EndsWith('.');

    private void Add(Row row)
    {
        if (_rows.Count >= MaxRows) throw new InvalidDataException("Too many profile entries.");
        _rows.Add(row);
    }

    private static byte[] ReadBytes(FileInfo item)
    {
        CheckEntry(item);
        using var file = item.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != item.Length || file.Length > MaxBytes)
            throw new InvalidDataException("Invalid metadata length.");
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new IOException("Metadata changed.");
        return bytes;
    }

    private string ReadText(string path)
    {
        var item = new FileInfo(path);
        CheckEntry(item);
        if (item.Length > MaxBytes - _bytes || _sources.Count >= MaxFiles)
            throw new InvalidDataException("Too much profile metadata.");
        var bytes = ReadBytes(item);
        _bytes += bytes.Length;
        _sources.Add(path, (bytes.Length, item.LastWriteTimeUtc.Ticks, SHA256.HashData(bytes)));
        return Utf8.GetString(bytes).TrimStart('\uFEFF');
    }

    private void Recheck(CancellationToken token)
    {
        foreach (var (path, stamp) in _archives)
        {
            token.ThrowIfCancellationRequested();
            var archive = new FileInfo(path);
            CheckEntry(archive.Directory!);
            CheckEntry(archive);
            if (archive.Length != stamp.Size || archive.LastWriteTimeUtc.Ticks != stamp.Time)
                throw new IOException("Archive changed while reading the preview.");
        }
        foreach (var (path, stamp) in _sources)
        {
            token.ThrowIfCancellationRequested();
            var item = new FileInfo(path);
            for (var dir = item.Directory; dir != null; dir = dir.Parent) CheckEntry(dir);
            CheckEntry(item);
            if (item.Length != stamp.Size || item.LastWriteTimeUtc.Ticks != stamp.Time ||
                !SHA256.HashData(ReadBytes(item)).AsSpan().SequenceEqual(stamp.Digest))
                throw new IOException("Source changed while reading the preview.");
        }
    }

    private Dictionary<string, string> Metadata(string path)
    {
        if (_cache.TryGetValue(path, out var known)) return known;
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _cache.Add(path, fields);
        if (!File.Exists(path)) return fields;
        using var text = new StringReader(ReadText(path));
        var section = "";
        while (text.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';') continue;
            if (line[0] == '[' && line[^1] == ']')
            {
                section = line[1..^1].ToUpperInvariant();
                continue;
            }
            if (section is not ("GENERAL" or "INSTALLEDFILES")) continue;
            var split = line.IndexOf('=', StringComparison.Ordinal);
            if (split < 1) continue;
            var key = line[..split].Trim();
            if (section is "INSTALLEDFILES") key = "files/" + key;
            if (key.ToUpperInvariant() is not ("GAMENAME" or "MODID" or "FILEID" or "INSTALLATIONFILE" or
                "FILES/SIZE" or "FILES/1\\MODID" or "FILES/1\\FILEID")) continue;
            var value = line[(split + 1)..].Trim().Trim('"');
            if (value.Length > 512 || value.Any(char.IsControl) || !fields.TryAdd(key, value))
                throw new InvalidDataException("Ambiguous metadata.");
        }
        return fields;
    }

    private void ReadOrganizer(string root, CancellationToken token)
    {
        var profiles = new DirectoryInfo(Path.Combine(root, "profiles"));
        CheckEntry(profiles);
        var mods = new DirectoryInfo(Path.Combine(root, "mods"));
        if (mods.Exists) CheckEntry(mods);
        var downloads = new DirectoryInfo(Path.Combine(root, "downloads"));
        if (downloads.Exists) CheckEntry(downloads);
        var count = 0;
        foreach (var profile in profiles.EnumerateDirectories().Take(513).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (++count > 512) throw new InvalidDataException("Too many profiles.");
            CheckEntry(profile);
            var path = Path.Combine(profile.FullName, "modlist.txt");
            if (!File.Exists(path))
            {
                Add(new Row(profile.Name, "modlist.txt", null, 0, Evidence.Unsupported, ""));
                continue;
            }
            ReadModList(profile.Name, path, mods, downloads, token);
            foreach (var file in new[] { "plugins.txt", "loadorder.txt" })
            {
                var list = Path.Combine(profile.FullName, file);
                if (File.Exists(list))
                {
                    var lines = ReadText(list).Split('\n').Count(line => line.Trim().Length != 0 && !line.TrimStart().StartsWith('#'));
                    Add(new Row(profile.Name, file, null, 0, Evidence.Decide, lines.ToString(CultureInfo.InvariantCulture)));
                }
            }
        }
        if (count == 0) throw new InvalidDataException("No MO2 profiles.");
        var overwrite = new DirectoryInfo(Path.Combine(root, "overwrite"));
        if (!overwrite.Exists) return;
        CheckEntry(overwrite);
        if (overwrite.EnumerateFileSystemInfos().Any()) Add(new Row("MO2", overwrite.Name, null, 0, Evidence.Overwrite, ""));
    }

    private void ReadModList(string profile, string path, DirectoryInfo mods, DirectoryInfo downloads, CancellationToken token)
    {
        using var list = new StringReader(ReadText(path));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        while (list.ReadLine() is { } raw)
        {
            token.ThrowIfCancellationRequested();
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var marker = line[0];
            var name = marker is '+' or '-' or '*' ? line[1..].Trim() : line;
            if (!Leaf(name)) throw new InvalidDataException("Invalid profile entry.");
            var row = new Row(profile, name, marker != '-', ++position, Evidence.Decide, "");
            if (!seen.Add(name)) throw new InvalidDataException("Ambiguous mod name.");
            if (name.EndsWith("_separator", StringComparison.OrdinalIgnoreCase))
                Add(row with { Enabled = null, Status = Evidence.Separator });
            else if (marker == '*') Add(row with { Status = Evidence.Unsupported });
            else Add(DescribeMod(row, mods, downloads));
        }
    }

    private Row DescribeMod(Row row, DirectoryInfo mods, DirectoryInfo downloads)
    {
        if (!mods.Exists) return row with { Status = Evidence.Missing };
        CheckEntry(mods);
        var folder = new DirectoryInfo(Path.Combine(mods.FullName, row.Name));
        if (!folder.Exists) return row with { Status = Evidence.Missing };
        CheckEntry(folder);
        var mod = Metadata(Path.Combine(folder.FullName, "meta.ini"));
        var archive = mod.GetValueOrDefault("installationFile", "");
        if (!Leaf(archive) || !downloads.Exists) return row with { Status = Evidence.Missing };
        CheckEntry(downloads);
        var file = new FileInfo(Path.Combine(downloads.FullName, archive));
        if (!file.Exists) return row with { Status = Evidence.Missing, Detail = archive };
        CheckEntry(file);
        _archives.TryAdd(file.FullName, (file.Length, file.LastWriteTimeUtc.Ticks));
        var result = row with { Detail = $"{archive} · {ArchiveSize.Format(file.Length)}" };
        if (!ArchiveReview.Supports(archive)) return result with { Status = Evidence.Unsupported };
        if (file.Length == 0) return result with { Status = Evidence.Missing };
        var source = Metadata(file.FullName + ".meta");
        return result with { Status = Match(mod, source) };
    }

    private static Evidence Match(Dictionary<string, string> mod, Dictionary<string, string> source)
    {
        if (!uint.TryParse(mod.GetValueOrDefault("files/size"), CultureInfo.InvariantCulture, out var count) || count == 0)
            return Evidence.Decide;
        if (count > 1) return Evidence.Ambiguous;
        var game = mod.GetValueOrDefault("gameName");
        if (string.IsNullOrWhiteSpace(game) || !string.Equals(game, source.GetValueOrDefault("gameName"), StringComparison.OrdinalIgnoreCase))
            return Evidence.Decide;
        foreach (var key in new[] { "modid", "fileid" })
        {
            if (!uint.TryParse(source.GetValueOrDefault(key), CultureInfo.InvariantCulture, out var id) || id == 0 ||
                !uint.TryParse(mod.GetValueOrDefault("files/1\\" + key), CultureInfo.InvariantCulture, out var installed) ||
                id != installed) return Evidence.Decide;
        }
        return string.Equals(mod.GetValueOrDefault("modid"), source.GetValueOrDefault("modid"), StringComparison.Ordinal)
            ? Evidence.Identifiers : Evidence.Decide;
    }

    private void ReadVortex(string path, CancellationToken token)
    {
        if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a Vortex JSON deployment manifest.");
        using var document = JsonDocument.Parse(ReadText(path),
            new JsonDocumentOptions { MaxDepth = 12, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var schema) || schema != 1 ||
            !root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array ||
            files.GetArrayLength() > MaxFiles)
            throw new InvalidDataException("Unsupported Vortex deployment manifest.");
        var game = Text(root, "gameId") ?? "Vortex";
        var method = Text(root, "deploymentMethod") ?? "?";
        var counts = new Dictionary<(string Name, bool Merged), int>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in files.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var mod = Text(item, "source");
            var relative = Text(item, "relPath");
            var target = Text(item, "target");
            if (mod == null || !Leaf(mod) || relative == null || !SafeRelative(relative) ||
                (!string.IsNullOrEmpty(target) && !SafeRelative(target)))
                throw new InvalidDataException("Invalid Vortex entry.");
            var key = $"{target}/{relative}".Replace('\\', '/');
            if (!paths.Add(key)) throw new InvalidDataException("Duplicate Vortex destination.");
            var combined = item.TryGetProperty("merged", out var merged) && merged.ValueKind == JsonValueKind.Array &&
                merged.GetArrayLength() != 0;
            counts[(mod, combined)] = counts.GetValueOrDefault((mod, combined)) + 1;
        }
        foreach (var (key, count) in counts.OrderBy(pair => pair.Key.Name, StringComparer.Ordinal))
        {
            Add(new Row(game, key.Name, null, 0, key.Merged ? Evidence.Merged : Evidence.Deployed, $"{method} · {count}"));
        }
    }

    private static bool SafeRelative(string path) => path.Replace('\\', '/').Split('/').All(Leaf);

    private static string? Text(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected a JSON object.");
        if (!obj.TryGetProperty(key, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: <= 2048 } text ||
            text.Any(char.IsControl)) throw new InvalidDataException("Invalid manifest field.");
        return text;
    }
}
