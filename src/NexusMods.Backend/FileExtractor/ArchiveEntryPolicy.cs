using System.Text;

namespace NexusMods.Backend.FileExtractor;

/// <summary>Validate decoded archive names before either extractor creates a file.</summary>
internal sealed class ArchiveEntryPolicy
{
    private readonly Dictionary<string, bool> _types = new(StringComparer.OrdinalIgnoreCase);
    private long _remaining = 16L * 1024 * 1024 * 1024;
    private int _entries;
    private int _pathBudget = 32 * 1024 * 1024;
    private int _characters = 32 * 1024 * 1024;

    internal static void RequireEmpty(string destination)
    {
        var folder = new DirectoryInfo(destination);
        if (folder.LinkTarget != null || (folder.Exists &&
            (folder.Attributes.HasFlag(FileAttributes.ReparsePoint) || folder.EnumerateFileSystemInfos().Any())))
            throw new FileExtractionException("A new or empty extraction directory is required.");
    }

    internal string Register(string raw, bool directory, bool link, long length)
    {
        if (link || length < 0 || length > 4L * 1024 * 1024 * 1024 || length > _remaining ||
            directory && length != 0 || ++_entries > 100_000)
            throw new FileExtractionException("Unsupported archive entry or size limit exceeded.");
        _remaining -= length;
        if (raw.Length is 0 or > 1024 || (_characters -= raw.Length) < 0 ||
            raw.Any(c => char.IsControl(c) || c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069') ||
            raw.IndexOfAny(['<', '>', ':', '"', '|', '?', '*', '\ufffd']) >= 0)
            throw new FileExtractionException("Invalid archive entry name.");
        var portable = raw.Replace('\\', '/');
        if (directory && portable.EndsWith('/')) portable = portable[..^1];
        if (directory && portable is ".") return string.Empty;
        var parts = portable.Split('/');
        if (parts.Length > 128) throw new FileExtractionException("Archive path is too deep.");
        var path = "";
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part is "." && i < parts.Length - 1) continue;
            var trimmed = part.TrimEnd(' ', '.');
            if (part.Length > 255 || trimmed.Length == 0 || Device(trimmed))
                throw new FileExtractionException("Invalid archive path component.");
            path = path.Length == 0 ? trimmed : path + "/" + trimmed;
            var isDirectory = directory || i < parts.Length - 1;
            var key = path.Normalize(NormalizationForm.FormC);
            if (_types.TryAdd(key, isDirectory))
            {
                if (_types.Count > 200_000 || (_pathBudget -= key.Length) < 0)
                    throw new FileExtractionException("Too many archive paths.");
            }
            else if (!isDirectory || !_types[key])
                throw new FileExtractionException("Ambiguous archive destination.");
        }
        return path;
    }

    private static bool Device(string name)
    {
        var stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        if (stem is "NUL" or "AUX" or "CON" or "PRN" or "CONIN$" or "CONOUT$" or "CLOCK$") return true;
        return stem.Length == 4 && stem[..3] is ("LPT" or "COM") && stem[3] is (>= '0' and <= '9' or '¹' or '²' or '³');
    }
}
