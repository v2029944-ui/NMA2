using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Localization;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>An explicit integrity scan reads the complete game files, not directory timestamps or a sample.</summary>
internal static class GameIndexScanner
{
    internal static async Task<Dictionary<GamePath, IndexFileResult>> ReadAsync(
        GameInstallation game, IGamePathFilter filter, CancellationToken token)
    {
        var root = game.Locations[LocationId.Game].Path;
        var folder = new DirectoryInfo(root.GetFullPath());
        for (var parent = folder; parent != null; parent = parent.Parent) Check(parent);

        var results = new Dictionary<GamePath, IndexFileResult>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(folder);
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            Check(directory);
            foreach (var item in directory.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                Check(item);
                if (item is DirectoryInfo child)
                {
                    pending.Push(child);
                    continue;
                }

                var path = game.Locations.ToGamePath(root.FileSystem.FromUnsanitizedFullPath(item.FullName));
                if (path.LocationId != LocationId.Game || filter.ShouldFilter(path)) continue;
                var entry = await ReadFileAsync(path, (FileInfo)item, token).ConfigureAwait(false);
                if (!results.TryAdd(path, entry)) throw new IOException(UiText.GameReviewIndexStale);
            }
        }
        return results;
    }

    private static void Check(FileSystemInfo entry)
    {
        entry.Refresh();
        if (!entry.Exists || entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || entry.LinkTarget != null)
            throw new IOException(UiMessage.Format(UiText.ApplyReadFailed, entry.Name));
    }

    private static async Task<IndexFileResult> ReadFileAsync(GamePath path, FileInfo file, CancellationToken token)
    {
        var size = file.Length;
        var modified = file.LastWriteTimeUtc;
        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = await Xx3Hasher.HashAsync(stream, cancellationToken: token).ConfigureAwait(false);
        Check(file);
        if (file.Length != size || stream.Length != size || file.LastWriteTimeUtc != modified)
            throw new IOException(UiText.GameReviewIndexStale);

        return new IndexFileResult(path, hash, Size.FromLong(size), new DateTimeOffset(modified));
    }
}
