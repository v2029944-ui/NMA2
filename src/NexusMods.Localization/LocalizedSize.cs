using System.Globalization;

namespace NexusMods.Sdk.Localization;

/// <summary>Localize sizes measured in powers of 1024 consistently across tables, menus and previews.</summary>
public static class LocalizedSize
{
    public static string Format(double bytes, string pattern = "0.##")
    {
        var (scale, unit) = Math.Abs(bytes) switch
        {
            >= 1L << 60 => (1L << 60, UiText.Eib),
            >= 1L << 50 => (1L << 50, UiText.Pib),
            >= 1L << 40 => (1L << 40, UiText.Tib),
            >= 1L << 30 => (1L << 30, UiText.Gib),
            >= 1L << 20 => (1L << 20, UiText.Mib),
            >= 1L << 10 => (1L << 10, UiText.Kib),
            _ => (1L, UiText.Bytes),
        };
        return string.Concat((bytes / scale).ToString(pattern, CultureInfo.CurrentCulture), " ", unit);
    }

    public static string Compact(ulong bytes) => Format(bytes, "0.#");

    public static string PerSecond(string value) =>
        UiMessage.Format(UiText.SizePerSecond, value);
}
