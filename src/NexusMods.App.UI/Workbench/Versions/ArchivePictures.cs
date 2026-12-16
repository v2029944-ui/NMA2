using System.Globalization;
using System.Text.RegularExpressions;
using NexusMods.Hashing.xxHash3;

namespace NexusMods.App.UI.Workbench;

/// <summary>Collect explicit artwork, not arbitrary textures. Keep the index bounded even for large packs.</summary>
internal sealed partial class ArchivePictures
{
    internal const int MaxCount = 12;
    private readonly List<(int Rank, string Path, Hash Hash)> _entries = [];

    [GeneratedRegex(@"^(preview|cover|thumbnail|screenshot|screen|banner|превью|обложка|скриншот|скрин)[ _.-]*\(?[0-9]{1,4}\)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Numbered();

    internal static int Rank(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".webp")) return 100;
        var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        var index = name switch
        {
            "preview" or "превью" => 0,
            "cover" or "обложка" => 1,
            "thumbnail" => 2,
            "screenshot" => 3,
            "banner" => 4,
            "logo" => 5,
            "icon" => 6,
            _ => 100,
        };
        if (index < 100) return index;
        if (Numbered().IsMatch(name) || name is "скриншот" or "скрин" or "screen") return 7;
        var parent = Path.GetFileName(Path.GetDirectoryName(path))?.ToLowerInvariant();
        return parent is "screenshots" or "screens" or "previews" or "скриншоты" or "превью" ? 8 : 100;
    }

    internal void Add(int rank, string path, Hash hash)
    {
        if (rank >= 100) return;
        // Prefer numbered shots over small logos and sort 2 before 10.
        if (rank is 5 or 6) rank += 4;
        var index = _entries.FindIndex(item => item.Rank > rank ||
            item.Rank == rank && CultureInfo.InvariantCulture.CompareInfo.Compare(item.Path, path,
                CompareOptions.NumericOrdering | CompareOptions.IgnoreCase) > 0);
        if (index < 0) index = _entries.Count;
        var previous = _entries.FindIndex(item => item.Hash == hash);
        if (previous >= 0)
        {
            if (previous < index) return;
            _entries.RemoveAt(previous);
        }
        if (index >= MaxCount) return;
        _entries.Insert(index, (rank, path, hash));
        if (_entries.Count > MaxCount) _entries.RemoveAt(MaxCount);
    }

    internal Hash[] ToArray() => _entries.Select(x => x.Hash).ToArray();
}
