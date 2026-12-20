using System.Security.Cryptography;

namespace NexusMods.Features.Updates;

/// <summary>A local suggestion, never an authorization to install. The digest binds a
/// later explicit choice to these bytes. It does not attest to the remote file.</summary>
internal sealed record BrowserArchive(string FullPath, string Fingerprint)
{
    internal static bool IsLocalFile(string path)
    {
        if (!ArchiveReview.Supports(path) || !Path.IsPathFullyQualified(path) ||
            !IsLocalDirectory(Path.GetDirectoryName(path))) return false;
        var file = new FileInfo(path);
        return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    private static bool IsLocalDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            (OperatingSystem.IsWindows() && path.StartsWith(@"\\", StringComparison.Ordinal))) return false;
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        return true;
    }

    internal static async Task<BrowserArchive?> FindAsync(string folder, ulong page, string name, string version,
        long expectedSize, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsLocalDirectory(folder) || expectedSize <= 0) return null;
        FileInfo? candidate = null;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            token.ThrowIfCancellationRequested();
            if (!ArchiveReview.Supports(file.Name) || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                !ModDetails.MatchesDownload(file.Name, file.Length, page, name, version, expectedSize)) continue;
            if (candidate != null) return null;
            candidate = file;
        }
        if (candidate == null || !IsLocalFile(candidate.FullName)) return null;

        using var stream = new FileStream(candidate.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length != expectedSize) return null;
        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        if (stream.Position != expectedSize || stream.Length != expectedSize || !IsLocalFile(candidate.FullName)) return null;
        return new BrowserArchive(candidate.FullName, Convert.ToHexString(hash));
    }

    internal static void RequireMatch(string path, string? expected, string actual)
    {
        if (!IsLocalFile(path) || (expected != null && !expected.Equals(actual, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The selected archive changed. Select the completed download again.");
    }
}
