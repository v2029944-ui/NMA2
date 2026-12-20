using System.Globalization;

namespace NexusMods.Sdk.Localization;

/// <summary>Localize sizes measured in powers of 1024 consistently across tables, menus and previews.</summary>
public static class LocalizedSize
{
    public static string Format(double bytes, string pattern = "0.##")
    {
        var unit = UnitFor(bytes);
        return string.Concat((bytes / unit.Scale).ToString(pattern, CultureInfo.CurrentCulture), " ", unit.Label);
    }

    // The table used English unit abbreviations before localization. Keep them
    // as standalone search terms without changing the displayed byte count.
    public static bool MatchesUnitAlias(ulong bytes, string text, StringComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length is < 1 or > 3) return false;
        var unit = UnitFor(bytes);
        return text.Equals(unit.Legacy, comparison) || text.Equals(unit.Binary, comparison);
    }

    private static (long Scale, string Label, string Legacy, string Binary) UnitFor(double bytes) =>
        Math.Abs(bytes) switch
        {
            >= 1L << 60 => (1L << 60, UiText.Eib, "EB", "EiB"),
            >= 1L << 50 => (1L << 50, UiText.Pib, "PB", "PiB"),
            >= 1L << 40 => (1L << 40, UiText.Tib, "TB", "TiB"),
            >= 1L << 30 => (1L << 30, UiText.Gib, "GB", "GiB"),
            >= 1L << 20 => (1L << 20, UiText.Mib, "MB", "MiB"),
            >= 1L << 10 => (1L << 10, UiText.Kib, "KB", "KiB"),
            _ => (1L, UiText.Bytes, "B", "B"),
        };

    public static string Compact(ulong bytes) => Format(bytes, "0.#");

    public static string PerSecond(string value) =>
        UiMessage.Format(UiText.SizePerSecond, value);
}
