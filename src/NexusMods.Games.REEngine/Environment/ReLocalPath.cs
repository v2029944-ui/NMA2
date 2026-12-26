using System.Buffers;
using System.Text;

namespace NexusMods.Games.REEngine;

internal static class ReLocalPath
{
    private static readonly SearchValues<char> Forbidden = SearchValues.Create("<>:\"/\\|?*");

    internal static string Normalize(string path, bool directory)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 32767 || !WellFormed(path) || !Path.IsPathFullyQualified(path))
            throw new ReLocalException(ReEvidenceStatus.UnsafePath);
        var value = OperatingSystem.IsWindows() ? path.Replace('/', '\\') : path;
        var root = Path.GetPathRoot(value);
        if (root is null || (OperatingSystem.IsWindows() ? root.Length != 3 || !char.IsAsciiLetter(root[0]) : !root.Equals("/", StringComparison.Ordinal)))
            throw new ReLocalException(ReEvidenceStatus.UnsafePath);
        if (directory) value = Path.TrimEndingDirectorySeparator(value);
        if (value.Length <= root.Length || !ValidRelative(value[root.Length..]))
            throw new ReLocalException(ReEvidenceStatus.UnsafePath);
        return value;
    }

    // UTF-8 paths and JSON must never replace an unpaired surrogate with another object's name.
    private static bool WellFormed(ReadOnlySpan<char> path)
    {
        while (!path.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(path, out _, out var consumed) != OperationStatus.Done) return false;
            path = path[consumed..];
        }
        return true;
    }

    internal static bool ValidRelative(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Length > 32767) return false;
        var parts = relative.Split(Path.DirectorySeparatorChar);
        return parts.Length <= 128 && parts.All(ValidComponent);
    }

    private static bool ValidComponent(string name)
    {
        if (name.Length is 0 or > 255 || name[^1] is '.' or ' ' ||
            name.AsSpan().ContainsAny(Forbidden) || name.Any(char.IsControl))
            return false;
        var dot = name.IndexOf('.', StringComparison.Ordinal);
        var stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ').ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$") &&
            !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
              stem[3] is >= '0' and <= '9' or '¹' or '²' or '³');
    }
}
