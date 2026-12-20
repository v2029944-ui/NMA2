namespace NexusMods.Features.Updates;

internal static class LocalDownloadPath
{
    // Only ordinary rooted drive names are accepted on Windows. Reject device,
    // UNC and mixed-separator prefixes before asking the OS about any ancestors.
    internal static bool HasDriveRoot(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';

    internal static bool IsLocal(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith("//", StringComparison.Ordinal)) return false;
        if (!OperatingSystem.IsWindows()) return true;
        if (!HasDriveRoot(path) || path.AsSpan(2).Contains(':')) return false;
        return new DriveInfo(path[..3]).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram;
    }

    internal static bool IsDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !IsLocal(path)) return false;
        var ancestors = new Stack<DirectoryInfo>();
        for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent) ancestors.Push(dir);
        foreach (var dir in ancestors)
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint) || dir.LinkTarget != null) return false;
        return true;
    }
}
