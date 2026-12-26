using System.Globalization;
using System.Text;

namespace NexusMods.Games.REEngine;

/// <summary>Validate spelling before looking for a root. Only separators may be rewritten for display.</summary>
internal static class RePackageNames
{
    internal static string? Relative(string? raw, bool directory = false)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length > 1025) return null;
        if (directory && raw[^1] is '/' or '\\') raw = raw[..^1];
        var name = raw.Replace('\\', '/');
        if (!RePackagePath.IsValid(name)) return null;
        foreach (var part in name.AsSpan().Split('/'))
        {
            var component = name.AsSpan(part);
            var tilde = component.IndexOf('~');
            if (tilde is >= 1 and <= 6 && tilde + 1 < component.Length && char.IsAsciiDigit(component[tilde + 1]))
                return null;
        }

        if (Ascii.IsValid(name)) return name;
        if (HasHiddenText(name)) return null;
        var compatible = name.Normalize(NormalizationForm.FormKC);
        if (compatible.AsSpan().Count('/') != name.AsSpan().Count('/') || !RePackagePath.IsValid(compatible))
            return null;
        return name;
    }

    internal static bool HasHiddenText(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format || rune.Value is 0xFFFD or 0x2044 or 0x2215 or 0x29F8)
                return true;
        }

        return false;
    }

    internal static string Key(string name) => Ascii.IsValid(name) ? name : name.Normalize();

    internal static string Leaf(string name) => name[(name.LastIndexOf('/') + 1)..];

    internal static bool HasExtension(string name, string extension) =>
        name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && name.LastIndexOf('/') + 1 < name.Length - extension.Length;

    internal static bool IsSha256(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
}
