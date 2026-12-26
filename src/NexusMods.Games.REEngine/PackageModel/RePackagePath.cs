using System.Text;

namespace NexusMods.Games.REEngine;

/// <summary>Canonical slash-separated relative names. Never trim or repair an invalid input.</summary>
internal static class RePackagePath
{
    internal static bool IsValid(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 1024) return false;
        var depth = 0;
        foreach (var range in path.AsSpan().Split('/'))
        {
            if (++depth > 32 || !ValidComponent(path.AsSpan(range))) return false;
        }

        return true;
    }

    private static bool ValidComponent(ReadOnlySpan<char> part)
    {
        if (part.Length is 0 or > 255 || part[^1] is ' ' or '.') return false;
        foreach (var rune in part.EnumerateRunes())
        {
            if (Rune.IsControl(rune) || rune.Value is '<' or '>' or ':' or '"' or '\\' or '|' or '?' or '*' or
                0xFFFD or >= 0x2028 and <= 0x202E or >= 0x2066 and <= 0x2069)
            {
                return false;
            }
        }

        var dot = part.IndexOf('.');
        var stem = (dot < 0 ? part : part[..dot]).TrimEnd();
        if (stem.Length is < 3 or > 7) return true;
        var name = stem.ToString().ToUpperInvariant();
        if (name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$") return false;
        return name.Length != 4 || name[..3] is not ("COM" or "LPT") ||
               name[3] is not (>= '0' and <= '9' or '¹' or '²' or '³');
    }
}
