using Avalonia.Media;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

public sealed record ArchiveRow(string Name, string Description, string Tooltip)
{
    public string Format => string.Equals(Path.GetExtension(Name), ".7z", StringComparison.OrdinalIgnoreCase) ? "7z" : "ZIP";

    internal static ArchiveRow Create(string path, ArchiveSummary? summary)
    {
        var name = System.IO.Path.GetFileName(path);
        if (summary == null) return new ArchiveRow(name, "—", name);
        var subtitle = string.Format(UiText.Stats, summary.Files, FormatSize(summary.Bytes));
        var mods = string.Join("\n", summary.Mods.Take(32).Select(m => $"{m.Name} {m.Version}  ·  {m.Id}"));
        return new ArchiveRow(name, subtitle, $"{name}\n{subtitle}\n{mods}".TrimEnd());
    }

    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:N1} {UiText.Gib}",
        >= 1048576 => $"{bytes / 1048576d:N1} {UiText.Mib}",
        >= 1024 => $"{bytes / 1024d:N1} {UiText.Kib}",
        _ => $"{bytes} {UiText.Bytes}",
    };
}

public sealed record FindingRow(string Kind, string Label, string Summary, string Details, IBrush Dot)
{
    private static readonly IBrush ErrorBrush = Brush.Parse("#FF879B");
    private static readonly IBrush ConflictBrush = Brush.Parse("#FFBD77");
    private static readonly IBrush DependencyBrush = Brush.Parse("#C2A8FF");
    private static readonly IBrush MatchBrush = Brush.Parse("#79DEBD");

    public static FindingRow Create(Finding finding, IReadOnlyList<string> paths)
    {
        var title = finding.Code switch
        {
            "different" => UiText.FileOverlap,
            "identical" => UiText.FullMatch,
            "sameId" => UiText.SameId,
            "outdated" => UiText.OldId,
            "missing" => UiText.MissingId,
            "unknownVersion" => UiText.UnknownDepVersion,
            "uncheckedManifest" => UiText.UncheckedManifest,
            "unsafePath" => UiText.UnsafePath,
            "link" => UiText.UnsafeLink,
            "badData" => UiText.CorruptData,
            "repeatedName" => UiText.RepeatedName,
            "unsupported" => UiText.BadCompression,
            "limit" => UiText.TooLarge,
            "empty" => UiText.EmptyArchive,
            "fileAsDirectory" => UiText.SharedPath,
            "read" => UiText.ReadArchive,
            _ => UiText.InvalidArchive,
        };
        var (brush, help) = finding.Kind switch
        {
            "conflict" => (ConflictBrush, finding.Code == "sameId" ? UiText.HowToSameId : UiText.HowToConflicts),
            "duplicate" => (MatchBrush, UiText.HowToDuplicate),
            "dependency" => (DependencyBrush, finding.Code switch
            {
                "uncheckedManifest" => UiText.CheckManifestHelp,
                "unknownVersion" => UiText.CheckVersionHelp,
                _ => UiText.HowToMissing,
            }),
            _ => (ErrorBrush, finding.Code == "limit" ? UiText.LimitsHelp : UiText.HowToFix),
        };
        var sources = string.Join("  ·  ", finding.Sources.Select(i => $"{i + 1}. {System.IO.Path.GetFileName(paths[i])}"));
        var version = string.IsNullOrWhiteSpace(finding.Detail) ? "" : "  ·  " + string.Format(UiText.RequiresVersion, finding.Detail);
        var path = string.IsNullOrEmpty(finding.Path) ? sources : finding.Path;
        var showSources = sources.Length != 0 && path != sources;
        var summary = showSources ? $"{title}{version}  ·  {sources}" : title + version;
        var description = showSources ? $"{title}{version}\n{sources}\n{help}" : $"{title}{version}\n{help}";
        return new FindingRow(finding.Kind, path, summary, description, brush);
    }
}
