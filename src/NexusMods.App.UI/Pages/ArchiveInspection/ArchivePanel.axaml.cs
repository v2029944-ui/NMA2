using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NexusMods.App.UI.Workbench;
using NexusMods.Sdk.Localization;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Features.Updates;
using Avalonia.Threading;
using NexusMods.App.UI.Windows;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed partial class ArchivePanel : ArchiveInputPanel
{
    private readonly List<string> _files = [];
    private ReviewReport? _report;
    private FindingRow[] _rows = [];
    private string _filter = "all";

    private IArchiveReview _reviewer = null!;
    internal bool HasQueue => _files.Count > 0;

    public ArchivePanel() => InitializeComponent();

    internal override void OnAttached()
    {
        base.OnAttached();
        _reviewer = Page.Services.GetRequiredService<IArchiveReview>();
    }

    internal void RestoreQueue()
    {
        var (files, report, selection) = Page.Session.ArchiveQueue;
        _files.Clear();
        _files.AddRange(files);
        SetReport(report, selection);
    }

    internal override void UpdateState(bool idle)
    {
        var idx = QueueList.SelectedIndex;
        EmptyView.IsVisible = !HasQueue;
        ScanView.IsVisible = HasQueue;
        ImportBar.IsVisible = HasQueue && idle;
        AddButton.IsEnabled = idle && _files.Count < ArchiveReview.MaxCount;
        ClearButton.IsEnabled = idle && HasQueue;
        UpButton.IsVisible = DownButton.IsVisible = RemoveButton.IsVisible = _files.Count > 1;
        UpButton.IsEnabled = idle && idx > 0;
        DownButton.IsEnabled = idle && idx >= 0 && idx < _files.Count - 1;
        RemoveButton.IsEnabled = idle && idx >= 0;
        RescanButton.IsEnabled = idle && HasQueue;
        ExportButton.IsEnabled = idle && _report != null;
        SearchBox.IsEnabled = Filters.IsEnabled = _report != null;
        QueueToLibrary.IsEnabled = idle && _report?.CanImport == true;
        ImportButton.Content = Page.Selected == null ? UiText.AddGame : UiText.ImportCopy;
        ImportButton.IsEnabled = idle && (Page.Selected == null || _report?.CanImport == true);
        ImportDescription.Text = _report?.Totals.Errors > 0 ? UiText.Blocking : Page.Selected == null ? UiText.NoProfile : UiText.NotApplied;
    }

    internal void AdjustHeight(bool compact) =>
        ReviewHint.IsVisible = !compact || _report is { } r && r.Totals.Count > r.Findings.Count;

    private void QueueChanged(object? sender, SelectionChangedEventArgs e) => Page.UpdateControls();

    internal override async Task ReceiveAsync(string[] paths)
    {
        var unique = paths.Except(_files, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        if (_files.Count + unique.Length > ArchiveReview.MaxCount) { Page.Notify(UiText.TooMany, true); return; }
        if (unique.Length == 0) { Page.Notify(UiText.AlreadyAdded); return; }
        var first = _files.Count;
        _files.AddRange(unique);
        await CheckAsync(first).ConfigureAwait(true);
    }

    private void Rescan(object? sender, RoutedEventArgs e) => UiOperation.Run(this, () => CheckAsync());

    internal async Task CheckAsync(int? selectIndex = null)
    {
        if (Page.Busy != Operation.None || _files.Count == 0) return;
        var idx = selectIndex ?? QueueList.SelectedIndex;
        _filter = "all";
        SearchBox.Text = string.Empty;
        SetReport(null, idx);
        await Page.RunAsync(Operation.Scan, UiText.Analyzing, async token =>
        {
            var paths = _files.ToArray();
            var progress = new Progress<int>(index =>
            {
                if (Page.Busy != Operation.Scan || Page.CurrentToken != token || token.IsCancellationRequested) return;
                Page.BusyText.Text = index == paths.Length ? UiText.ComparingFiles :
                    UiMessage.Format(UiText.CheckingFile, index + 1, paths.Length, Path.GetFileName(paths[index]));
            });
            var report = await _reviewer.ScanAsync(paths, token, progress).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            SetReport(report, idx);
        }).ConfigureAwait(true);
    }

    private void SetReport(ReviewReport? report, int idx)
    {
        _report = report;
        Page.Session.ArchiveQueue = (_files.ToArray(), report, idx);
        var totals = report?.Totals ?? new ReviewTotals(0, 0, 0, 0);
        QueueTitle.Text = $"{UiText.Queue}  {_files.Count}";
        ResultsTitle.Text = report == null ? UiText.Report :
            UiMessage.Format(UiText.Stats, report.Packages.Sum(p => p.Files), ArchiveRow.FormatSize(report.Packages.Sum(p => p.Bytes)));
        ReviewHint.Text = report is not null && totals.Count > report.Findings.Count ? UiText.LimitedResults : UiText.ReviewMore;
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
            "error" => 0,
            "conflict" => 1,
            "dependency" => 2,
            _ => 3,
        }).ToArray() ?? [];
        FilterRows();
        Page.UpdateControls();
    }

    private void FilterRows()
    {
        if (!Ready) return;
        var text = SearchBox.Text?.Trim() ?? "";
        var filtered = _rows.Where(r => (string.Equals(_filter, "all", StringComparison.Ordinal) || string.Equals(r.Kind, _filter, StringComparison.Ordinal)) &&
            (text.Length == 0 || r.Label.Contains(text, StringComparison.OrdinalIgnoreCase) ||
             r.Summary.Contains(text, StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach (var element in Filters.Children.OfType<Button>()) element.Classes.Set("active", string.Equals(element.Tag as string, _filter, StringComparison.Ordinal));
        ReportList.ItemsSource = filtered;
        ReportList.SelectedIndex = filtered.Length == 0 ? -1 : 0;
        EmptyFindings.IsVisible = filtered.Length == 0 && _report != null;
        EmptyFindings.Text = _rows.Length == 0 ? $"{UiText.NoIssues}\n{UiText.NotAVirusScan}" : UiText.NoResults;
    }

    private void Search(object? sender, TextChangedEventArgs e) => FilterRows();

    private void SelectFilter(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string kind }) _filter = kind;
        FilterRows();
    }

    private void CopyDetails(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (sender is not Button { DataContext: FindingRow row } || Page.Host?.Clipboard == null) return;
        try
        {
            await Page.Host.Clipboard.SetTextAsync($"{row.Label}\n{row.Details}").ConfigureAwait(true);
            Page.Notify(UiText.Copied);
        }
        catch (Exception ex) when (SupportDialog.CanReport(ex)) { Page.Failure(ex, UiText.SessionFailed); }
    });

    private void Export(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (_report is not { } report || Page.Host == null) return;
        await Page.RunAsync(Operation.Export, UiText.SaveReport, async token =>
        {
            var output = await Page.Host.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = UiText.SaveReport,
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType(UiText.SaveJson) { Patterns = ["*.json"] }],
                SuggestedFileName = $"NMA2-{DateTime.Now:yyyyMMdd-HHmm}.json",
                ShowOverwritePrompt = true,
            }).ConfigureAwait(true);
            if (output == null) return;
            if (output.TryGetLocalPath() is { } file && !Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Expected .json destination");
            var stream = await output.OpenWriteAsync().ConfigureAwait(true);
            await using (stream.ConfigureAwait(true))
            {
                if (stream.CanSeek) stream.SetLength(0);
                await report.ExportAsync(_files, stream, token).ConfigureAwait(true);
            }
            Page.Notify(UiText.Exported);
        }).ConfigureAwait(true);
    });

    private void MoveUp(object? sender, RoutedEventArgs e) => Move(-1);
    private void MoveDown(object? sender, RoutedEventArgs e) => Move(1);

    private void Move(int offset)
    {
        var a = QueueList.SelectedIndex;
        var b = a + offset;
        if (Page.Busy != Operation.None || a < 0 || b < 0 || b >= _files.Count) return;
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

    private void Remove(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        var idx = QueueList.SelectedIndex;
        if (Page.Busy != Operation.None || idx < 0) return;
        _files.RemoveAt(idx);
        if (_files.Count == 0) ClearQueue(sender, e);
        else await CheckAsync(idx).ConfigureAwait(true);
    });

    private void ClearQueue(object? sender, RoutedEventArgs e)
    {
        if (Page.Busy != Operation.None) return;
        _files.Clear();
        SetReport(null, -1);
        Page.NoticePanel.IsVisible = false;
    }

    private void SaveQueueToLibrary(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (_report is not { CanImport: true } report) return;
        await AddToVersionsAsync(_files.ToArray(), report).ConfigureAwait(true);
    });

    private void AskImport(object? sender, RoutedEventArgs e)
    {
        if (Page.Selected is not { } profile)
        {
            Page.AddGame(sender, e);
            return;
        }
        if (_report is not { CanImport: true } report) return;
        var paths = _files.ToArray();
        var details = UiMessage.Format(UiText.ImportInfo, paths.Length, profile.Name) + "\n\n" +
                      UiMessage.Format(UiText.ImportNotes, report.Totals.Conflicts, report.Totals.Dependencies);
        Page.Ask(UiText.BeforeImport, details, UiText.ImportCopy, (name, _) =>
            Page.RunAsync(Operation.Import, UiText.Verifying, async token =>
            {
                if (Page.Selected?.Id != profile.Id || _report != report || !_files.SequenceEqual(paths, StringComparer.Ordinal))
                {
                    Page.Notify(UiText.Changed, true);
                    return;
                }
                var progress = new Progress<int>(i =>
                {
                    if (Page.Busy == Operation.Import && !token.IsCancellationRequested)
                        Page.BusyText.Text = UiMessage.Format(UiText.InstallingFile, i + 1, paths.Length, Path.GetFileName(paths[i]));
                });
                var id = await Page.Profiles.ImportAsync(profile.Id, name, paths, report, progress, token).ConfigureAwait(true);
                Page.RefreshProfiles(id);
                Page.Notify(UiText.ImportReady);
            }), UiMessage.Format(UiText.NewCopy, profile.Name));
    }
}
