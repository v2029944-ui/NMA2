using System.Text.RegularExpressions;

namespace NexusMods.Sdk.Library;

/// <summary>Recognize explicit mod artwork without treating game textures as screenshots.</summary>
public static partial class ArchiveImage
{
    [GeneratedRegex(@"^(preview|cover|thumbnail|screenshot|screen|banner|превью|обложка|скриншот|скрин)[ _.-]*\(?[0-9]{1,4}\)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Numbered();

    public static int Rank(string path)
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
}
