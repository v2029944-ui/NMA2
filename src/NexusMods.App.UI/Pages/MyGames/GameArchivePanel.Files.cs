using Avalonia.Controls;
using NexusMods.Abstractions.Games;
using NexusMods.Sdk.Localization;
using ArchiveSnapshotData = NexusMods.Abstractions.Games.ArchiveInspection;

namespace NexusMods.App.UI.Pages.MyGames;

public sealed partial class GameArchivePanel
{
    private bool _historical;
    private bool _updating;
    private CancellationTokenSource? _filter;

    private void ShowReport(ArchiveSnapshotData report, bool historical = false)
    {
        _current = report;
        _historical = historical;
        OriginNote.Text = historical ? UiText.PkgSnapshot : UiText.PkgOrigin;
        Summary.Text = report.Status;
        PackageName.Text = report.Name;
        Byline.IsVisible = !string.IsNullOrEmpty(report.Author);
        Byline.Text = Byline.IsVisible ? $"{UiText.PkgBy} · {report.Author}" : null;
        Declared.IsVisible = !string.IsNullOrEmpty(report.Version);
        Declared.Text = Declared.IsVisible ? $"{UiText.PkgVersion} · {report.Version}" : null;
        ShowCover.IsVisible = report.Cover != null;
        ShowWebsite(historical ? null : report.Homepage);
        Risk.Text = report.PrimaryMessage;
        Risk.IsVisible = !string.IsNullOrEmpty(Risk.Text);
        Description.Text = report.Description;
        Description.IsVisible = !string.IsNullOrEmpty(report.Description);
        Digest.Text = report.Sha256 is null ? null : $"SHA-256 · {report.Sha256}";
        Digest.IsVisible = report.Sha256 != null;
        Details.ItemsSource = report.Information;
        Report.IsVisible = true;
        _updating = true;
        try
        {
            Sections.ItemsSource = new[] { UiText.All, UiText.PkgTargets, UiText.PkgDescription, UiText.PkgReview };
            Sections.SelectedIndex = 0;
            FindEntry.Text = string.Empty;
        }
        finally
        {
            _updating = false;
        }

        ShowRows(report, report.Lines);
    }

    private void ClearReport()
    {
        _current = null;
        StopFiltering();
        ClearCover();
        Report.IsVisible = false;
        ShowNotice(null);
        PackageName.Text = Byline.Text = Declared.Text = null;
        Description.Text = Digest.Text = EntryCount.Text = null;
        Risk.Text = OriginNote.Text = null;
        Details.ItemsSource = null;
        ShowWebsite(null);
        Entries.ItemsSource = null;
        Sections.ItemsSource = null;
        FindEntry.Text = null;
        ShowEntry();
    }

    private void StopFiltering()
    {
        var filter = _filter;
        _filter = null;
        filter?.Cancel();
    }

    private void FilterEntries()
    {
        if (_updating || _current is not { } current) return;
        StopFiltering();
        var section = Sections.SelectedIndex switch
        {
            1 => ArchiveSection.Destinations,
            2 => ArchiveSection.Description,
            3 => ArchiveSection.Review,
            _ => (ArchiveSection?)null,
        };
        var text = FindEntry.Text?.Trim() ?? string.Empty;
        if (!section.HasValue && text.Length == 0)
        {
            ShowRows(current, current.Lines);
            return;
        }

        var filter = new CancellationTokenSource();
        _filter = filter;
        UiOperation.Inspect(this, () => MatchAsync(current, section, text, filter));
    }

    private async Task MatchAsync(ArchiveSnapshotData report, ArchiveSection? section, string text, CancellationTokenSource filter)
    {
        try
        {
            var rows = await Task.Run(() => SelectRows(report, section, text, filter.Token), filter.Token).ConfigureAwait(true);
            if (ReferenceEquals(_filter, filter) && ReferenceEquals(_current, report) && Ready)
                ShowRows(report, rows);
        }
        finally
        {
            if (ReferenceEquals(_filter, filter)) _filter = null;
            filter.Dispose();
        }
    }

    private static List<ArchiveInspectionLine> SelectRows(ArchiveSnapshotData report, ArchiveSection? section,
        string text, CancellationToken token)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var items = new List<ArchiveInspectionLine>();
        foreach (var line in report.Lines)
        {
            token.ThrowIfCancellationRequested();
            if (section.HasValue && line.Section != section) continue;
            if (Matches(line, words)) items.Add(line);
        }

        return items;
    }

    private static bool Matches(ArchiveInspectionLine line, string[] words)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        foreach (var word in words)
        {
            if (!line.Name.Contains(word, comparison) && line.Destination?.Contains(word, comparison) != true &&
                !line.Role.Contains(word, comparison) && !line.Explanation.Contains(word, comparison)) return false;
        }

        return true;
    }

    private void ShowRows(ArchiveSnapshotData report, IReadOnlyList<ArchiveInspectionLine> rows)
    {
        Entries.SelectedIndex = -1;
        Entries.ItemsSource = rows;
        Sections.IsEnabled = FindEntry.IsEnabled = report.Lines.Length > 0;
        Nothing.IsVisible = rows.Count == 0 && report.Lines.Length > 0;
        Entries.IsVisible = report.Lines.Length > 0;
        var declared = report.DeclaredCount?.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) ?? "?";
        var counts = $"{rows.Count:N0} / {declared}";
        if (report.SourceBytes is { } bytes) counts += $"   ·   {UiText.Size} {LocalizedSize.Format(bytes)}";
        if (report.ExpandedBytes is { } size) counts += $"   ·   {UiText.PkgUnpacked} {LocalizedSize.Format(size)}";
        EntryCount.Text = counts;
        ShowEntry();
    }

    private void ShowEntry()
    {
        if (Entries.SelectedItem is not ArchiveInspectionLine line || _current is null)
        {
            Selection.IsVisible = false;
            Origin.Text = Related.Text = Target.Text = Explanation.Text = MemberHash.Text = null;
            return;
        }

        Origin.Text = $"{UiText.PkgFrom} #{line.Ordinal + 1} · {line.Name} · {LocalizedSize.Format(line.Bytes)}";
        Related.IsVisible = line.RelatedOrdinal != null;
        Related.Text = Related.IsVisible ? $"{UiText.PkgFrom} #{line.RelatedOrdinal + 1} · {line.RelatedName}" : null;
        Target.IsVisible = line.Destination != null;
        Target.Text = Target.IsVisible ? $"{UiText.PkgTarget} · {line.Destination}" : null;
        Explanation.Text = line.Explanation;
        MemberHash.Text = line.Sha256 == null ? null : $"SHA-256 · {line.Sha256}";
        MemberHash.IsVisible = line.Sha256 != null;
        Selection.IsVisible = true;
    }
}
