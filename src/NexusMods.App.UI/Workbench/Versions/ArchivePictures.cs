using System.Globalization;
using NexusMods.Sdk.Library;
using NexusMods.Hashing.xxHash3;

namespace NexusMods.App.UI.Workbench;

/// <summary>Collect explicit artwork, not arbitrary textures. Keep the index bounded even for large packs.</summary>
internal sealed class ArchivePictures
{
    internal const int MaxCount = 12;
    private readonly List<(int Rank, string Path, Hash Hash)> _entries = [];

    internal static int Rank(string path) => ArchiveImage.Rank(path);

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
