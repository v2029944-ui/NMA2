using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

public partial class WorkbenchView
{
    private readonly List<string> _files = [];
    private ReviewReport? _report;
    private FindingRow[] _rows = [];
    private string _filter = "all";

    private void DragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = _busy == Operation.None && !ConfirmPanel.IsVisible && e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Dropped(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        try
        {
            if (e.DataTransfer.TryGetFiles() is { } files)
                await AddArchivesAsync(files.Select(f => f.TryGetLocalPath()));
        }
        catch (Exception ex) { Failure(ex, UiText.ReadFailed); }
    }

    private async void Pick(object? sender, RoutedEventArgs e)
    {
        if (_busy != Operation.None || ConfirmPanel.IsVisible || Host == null) return;
        try
        {
            var selection = await Host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiText.PickArchives, AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType(UiText.ArchiveFilter) { Patterns = ["*.zip", "*.7z"], MimeTypes = ["application/zip", "application/x-7z-compressed"] }],
            });
            if (selection.Count != 0) await AddArchivesAsync(selection.Select(f => f.TryGetLocalPath()));
        }
        catch (Exception ex) { Failure(ex, UiText.ReadFailed); }
    }

    public async Task AddArchivesAsync(IEnumerable<string?> paths)
    {
        if (_busy != Operation.None || ConfirmPanel.IsVisible) return;
        var items = paths.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        if (items.Any(p => p == null || !Path.IsPathFullyQualified(p) || !ArchiveReview.Supports(p)))
        {
            Notify(UiText.SupportedArchives, true);
            return;
        }
        if (_tab == Tab.Versions)
        {
            await AddToVersionsAsync(items.OfType<string>().ToArray());
            return;
        }
        var unique = items.OfType<string>().Except(_files, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        if (_files.Count + unique.Length > ArchiveReview.MaxCount) { Notify(UiText.TooMany, true); return; }
        if (unique.Length == 0) { Notify(UiText.AlreadyAdded); return; }
        ChangeTab(Tab.Scan);
        var first = _files.Count;
        _files.AddRange(unique);
        await CheckAsync(first);
    }

    private async void Rescan(object? sender, RoutedEventArgs e) => await CheckAsync();

    private async Task CheckAsync(int? selectIndex = null)
    {
        if (_busy != Operation.None || _files.Count == 0) return;
        var idx = selectIndex ?? QueueList.SelectedIndex;
        _filter = "all";
        SearchBox.Text = string.Empty;
        SetReport(null, idx);
        await Run(Operation.Scan, UiText.Analyzing, async token =>
        {
            var paths = _files.ToArray();
            var progress = new Progress<int>(index =>
            {
                if (_busy != Operation.Scan || _cancellation?.Token != token || token.IsCancellationRequested) return;
                BusyText.Text = index == paths.Length ? UiText.ComparingFiles :
                    string.Format(UiText.CheckingFile, index + 1, paths.Length, Path.GetFileName(paths[index]));
            });
            var report = await ArchiveReview.ScanAsync(paths, token, progress);
            token.ThrowIfCancellationRequested();
            SetReport(report, idx);
        });
    }

    private void SetReport(ReviewReport? report, int idx)
    {
        _report = report;
        var totals = report?.Totals ?? new ReviewTotals(0, 0, 0, 0);
        QueueTitle.Text = $"{UiText.Queue}  {_files.Count}";
        ResultsTitle.Text = report == null ? UiText.Report :
            string.Format(UiText.Stats, report.Packages.Sum(p => p.Files), ArchiveRow.FormatSize(report.Packages.Sum(p => p.Bytes)));
        ReviewHint.Text = report is not null && totals.Count > report.Findings.Length ? UiText.LimitedResults : UiText.ReviewMore;
        QueueList.ItemsSource = _files.Select((file, i) => ArchiveRow.Create(file, report?.Packages[i])).ToArray();
        if (_files.Count > 0) QueueList.SelectedIndex = Math.Clamp(idx, 0, _files.Count - 1);
        AllFilter.Content = $"{UiText.All} {totals.Count}";
        ConflictFilter.Content = $"{UiText.CommonConflicts} {totals.Conflicts}";
        DependencyFilter.Content = $"{UiText.Dependencies} {totals.Dependencies}";
        DuplicateFilter.Content = $"{UiText.Duplicates} {totals.Duplicates}";
        ErrorFilter.Content = $"{UiText.Errors} {totals.Errors}";
        ErrorFilter.IsVisible = totals.Errors > 0;
        _rows = report?.Findings.Select(f => FindingRow.Create(f, _files)).OrderBy(f => f.Kind switch
        {
            "error" => 0, "conflict" => 1, "dependency" => 2, _ => 3,
        }).ToArray() ?? [];
        FilterRows();
        UpdateControls();
    }

    private void FilterRows()
    {
        if (!_loaded) return;
        var text = SearchBox.Text?.Trim() ?? "";
        var filtered = _rows.Where(r => (_filter == "all" || r.Kind == _filter) &&
            (text.Length == 0 || r.Label.Contains(text, StringComparison.OrdinalIgnoreCase) ||
             r.Summary.Contains(text, StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach (var element in Filters.Children.OfType<Button>()) element.Classes.Set("active", element.Tag as string == _filter);
        ReportList.ItemsSource = filtered;
        ReportList.SelectedIndex = filtered.Length == 0 ? -1 : 0;
        EmptyFindings.IsVisible = filtered.Length == 0 && _report != null;
        EmptyFindings.Text = _rows.Length == 0 ? $"{UiText.NoIssues}\n{UiText.NotAVirusScan}" : UiText.NoResults;
        DetailsPanel.IsVisible = filtered.Length != 0;
        if (ReportList.SelectedItem is FindingRow row) DetailsText.Text = row.Details;
    }

    private void Search(object? sender, TextChangedEventArgs e) => FilterRows();

    private void SelectFilter(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string kind }) _filter = kind;
        FilterRows();
    }

    private void FindingChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_loaded) return;
        DetailsPanel.IsVisible = ReportList.SelectedItem is FindingRow;
        if (ReportList.SelectedItem is FindingRow row) DetailsText.Text = row.Details;
    }

    private async void CopyDetails(object? sender, RoutedEventArgs e)
    {
        if (ReportList.SelectedItem is not FindingRow row || Host?.Clipboard == null) return;
        try
        {
            await Host.Clipboard.SetTextAsync($"{row.Label}\n{row.Details}");
            Notify(UiText.Copied);
        }
        catch (Exception ex) { Failure(ex, UiText.SessionFailed); }
    }

    private async void Export(object? sender, RoutedEventArgs e)
    {
        if (_report is not { } report || Host == null) return;
        await Run(Operation.Export, UiText.SaveReport, async token =>
        {
            var output = await Host.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = UiText.SaveReport, DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType(UiText.SaveJson) { Patterns = ["*.json"] }],
                SuggestedFileName = $"NMA2-{DateTime.Now:yyyyMMdd-HHmm}.json", ShowOverwritePrompt = true,
            });
            if (output == null) return;
            if (output.TryGetLocalPath() is { } file && !Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Expected .json destination");
            await using var stream = await output.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await report.ExportAsync(_files, stream, token);
            Notify(UiText.Exported);
        });
    }

    private void MoveUp(object? sender, RoutedEventArgs e) => Move(-1);
    private void MoveDown(object? sender, RoutedEventArgs e) => Move(1);

    private void Move(int offset)
    {
        var a = QueueList.SelectedIndex;
        var b = a + offset;
        if (_busy != Operation.None || a < 0 || b < 0 || b >= _files.Count) return;
        (_files[a], _files[b]) = (_files[b], _files[a]);
        if (_report is not { } report) { SetReport(null, b); return; }
        // Reordering changes source indices but not hashes or the reviewed file set.
        var summaries = report.Packages.ToArray();
        (summaries[a], summaries[b]) = (summaries[b], summaries[a]);
        var findings = report.Findings.Select(f => f with
        {
            Sources = f.Sources.Select(i => i == a ? b : i == b ? a : i).Order().ToArray()
        }).ToArray();
        SetReport(report with { Packages = summaries, Findings = findings }, b);
    }

    private async void Remove(object? sender, RoutedEventArgs e)
    {
        var idx = QueueList.SelectedIndex;
        if (_busy != Operation.None || idx < 0) return;
        _files.RemoveAt(idx);
        if (_files.Count == 0) ClearQueue(sender, e);
        else await CheckAsync(idx);
    }

    private void ClearQueue(object? sender, RoutedEventArgs e)
    {
        if (_busy != Operation.None) return;
        _files.Clear();
        SetReport(null, -1);
        NoticePanel.IsVisible = false;
    }
}
