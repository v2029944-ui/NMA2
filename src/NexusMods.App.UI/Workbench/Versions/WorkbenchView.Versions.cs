using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.ModUpdates;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

public partial class WorkbenchView
{
    private VersionCatalog? _catalog;
    private ModArtwork? _artwork;
    private Func<bool, Task>? _versionConfirmation;
    private CancellationTokenSource? _previews;
    private VersionRow[] _versions = [];
    private VersionRow[] _filteredVersions = [];
    private string _versionFilter = "all";

    private VersionRow? SelectedVersion => VersionList.SelectedItem as VersionRow;

    internal void OpenVersions(LoadoutId? profile, EntityId? item = null, VersionHint? offer = null)
    {
        if (_busy != Operation.None || ConfirmPanel.IsVisible) return;
        IsVisible = true;
        RefreshProfiles(profile ?? Selected?.Id);
        _versionFilter = "all";
        VersionSearch.Text = "";
        ChangeTab(Tab.Versions, reload: false);
        _ = ReadOfferAsync(item, offer);
    }

    internal async void ReviewLibraryUpdates(LoadoutId profile, IReadOnlySet<(EntityId File, EntityId Target)>? offers,
        bool keepOld)
    {
        if (_busy != Operation.None || ConfirmPanel.IsVisible) return;
        IsVisible = true;
        RefreshProfiles(profile);
        _versionFilter = "updates";
        VersionSearch.Text = "";
        ChangeTab(Tab.Versions, reload: false);
        await ReadVersionsAsync();
        if (_tab != Tab.Versions || NoticePanel.IsVisible || Selected?.Id != profile) return;
        var choices = _versions.Where(x => x.HasUpdate).Select(x => x.Choice).Where(c =>
            offers == null ? c.Installations.Any() : c.File.MetadataId is { } file &&
            (c.Next?.MetadataId ?? c.Download?.Id) is { } target && offers.Contains((file, target))).ToArray();
        AskBatch(choices, keepOld ? false : null);
    }

    private async Task ReadOfferAsync(EntityId? item, VersionHint? offer)
    {
        await ReadVersionsAsync(item);
        if (offer == null || NoticePanel.IsVisible || SelectedVersion is not { } row) return;
        // A stale button must never substitute a different update or expand into bulk cleanup.
        if (row.Choice.File.Id.Value != offer.File || row.Choice.NextVersion != offer.Target ||
            row.Choice.File.Info.Version != offer.Current || row.Profile != Selected?.Id)
        {
            Notify(UiText.VChanged, true);
            return;
        }
        if (offer.Update && row.HasUpdate) AskUpdate(row, row.Choice);
        else if (!offer.Update && row.CanRemove) ConfirmCleanup(row);
    }

    private void StopPreviews()
    {
        _previews?.Cancel();
        _previews?.Dispose();
        _previews = null;
    }

    private Task ReadVersionsAsync(EntityId? item = null) =>
        Run(Operation.ReadVersions, UiText.VLoading, token => ReloadVersionsAsync(token, item));

    private async Task ReloadVersionsAsync(CancellationToken token, EntityId? item = null)
    {
        if (_catalog == null || _artwork == null) return;
        var profile = Selected?.Id;
        var entries = await Task.Run(() => _catalog.ReadAsync(profile, token), token);
        token.ThrowIfCancellationRequested();
        StopPreviews();
        _previews = new CancellationTokenSource();
        _versions = entries.Select(x => new VersionRow(x, profile, _artwork, _catalog.DirectDownload, _previews.Token)).ToArray();
        FilterVersions(item);
        var transfers = _catalog.Pending().Length;
        TransferCount.IsVisible = transfers != 0;
        TransferCount.Text = transfers.ToString();
        RefreshTools();
    }

    private async void CheckVersions(object? sender, RoutedEventArgs e)
    {
        if (_catalog == null) return;
        await Run(Operation.ReadVersions, UiText.VChecking, async token =>
        {
            var online = _catalog.SignedIn;
            var failed = false;
            var result = (Status: CacheUpdaterResultStatus.NotLoggedIn, Missing: 0);
            if (online)
            {
                try { result = await _catalog.CheckOnlineAsync(Selected?.Id, token); }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    Failure(ex, UiText.VWebFail);
                    failed = true;
                }
            }
            await ReloadVersionsAsync(token);
            if (failed) return;
            var count = _versions.Where(r => r.HasUpdate).DistinctBy(r => r.Choice.Target).Count();
            var text = result.Status switch
            {
                CacheUpdaterResultStatus.Ok => string.Format(UiText.VChecked, count),
                CacheUpdaterResultStatus.NotLoggedIn => UiText.VOffline,
                _ => UiText.VThrottled,
            };
            if (result.Missing > 0) text += " " + string.Format(UiText.VPagesSkipped, result.Missing);
            Notify(text);
        });
    }

    private void VersionSearchChanged(object? sender, TextChangedEventArgs e) => FilterVersions();

    private void SetVersionFilter(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string filter }) return;
        _versionFilter = filter;
        FilterVersions();
    }

    private void FilterVersions(EntityId? item = null)
    {
        if (!_loaded) return;
        var selection = item ?? SelectedVersion?.Choice.File.Id.Value;
        var query = VersionSearch.Text?.Trim() ?? "";
        var matches = _versions.Where(r => query.Length == 0 || r.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || r.File.Contains(query, StringComparison.OrdinalIgnoreCase) || r.Version.Contains(query, StringComparison.OrdinalIgnoreCase)
            || r.Target.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        VAll.Content = string.Format(UiText.VCount, matches.Length);
        VUpdates.Content = $"{UiText.VFound} {matches.Count(r => r.HasUpdate)}";
        VOlder.Content = $"{UiText.VOld} {matches.Count(r => r.CanRemove)}";
        var pinned = matches.Count(r => r.Pinned);
        VPinned.IsVisible = pinned > 0 || _versionFilter == "pinned";
        PinnedCount.Text = pinned.ToString();
        foreach (var filter in VersionFilters.Children.OfType<Button>())
            filter.Classes.Set("active", filter.Tag as string == _versionFilter);
        _filteredVersions = _versionFilter switch
        {
            "updates" => matches.Where(r => r.HasUpdate).ToArray(),
            "pinned" => matches.Where(r => r.Pinned).ToArray(),
            "older" => matches.Where(r => r.CanRemove).ToArray(),
            _ => matches,
        };
        var count = _filteredVersions.Count(x => x.CanRemove);
        var updates = _filteredVersions.Where(r => r.HasUpdate && r.Choice.Installations.Any())
            .DistinctBy(r => r.Choice.Target).Count();
        UpdateAllButton.IsVisible = updates > 0;
        UpdateAllLabel.Text = $"{UiText.VUpdateAll} · {updates}";
        CleanVersionsButton.IsVisible = count > 0;
        CleanVersionsLabel.Text = $"{UiText.VClean} · {count}";
        VersionList.ItemsSource = _filteredVersions;
        var selected = selection.HasValue ? _filteredVersions.FirstOrDefault(r =>
            r.Choice.File.Id.Value == selection || r.Choice.File.PageId == selection ||
            r.Choice.File.MetadataId == selection || r.Choice.File.Uses.Any(u => u.Group.Value == selection)) : null;
        VersionList.SelectedItem = selected ?? _filteredVersions.FirstOrDefault();
        if (selected != null) VersionList.ScrollIntoView(selected);
        VersionEmpty.IsVisible = _filteredVersions.Length == 0;
        VersionHeaders.IsVisible = !VersionEmpty.IsVisible;
        var empty = _versions.Length == 0;
        VersionEmptyTitle.Text = empty ? UiText.VEmpty : _versionFilter == "older" && query.Length == 0 ?
            UiText.VNoVersions : UiText.VEmptyFilter;
        VersionEmptyHint.IsVisible = empty;
        ShowVersionDetails();
    }

    private void VersionSelection(object? sender, SelectionChangedEventArgs e)
    {
        if (_loaded) ShowVersionDetails();
    }

    private void ShowVersionDetails()
    {
        var row = SelectedVersion;
        VersionFooter.IsVisible = row != null;
        if (row == null) return;
        VersionFootName.Text = $"{row.Name}   ·   {row.Version}   ·   {row.Extra}";
        VersionFootInfo.Text = row.HasUsage ? row.Usage.Replace(Environment.NewLine, "    ·    ") : row.File;
        ToolTip.SetTip(VersionFootInfo, row.Description);
        ChooseFileButton.IsVisible = row.CanChooseFile;
        OpenModPageButton.IsVisible = row.Choice.File.PageId.HasValue ||
            (row.Installed && ModDetails.PageNumber(row.File).HasValue);
    }

    private async void VisitModPage(object? sender, RoutedEventArgs e)
    {
        if (_catalog == null || SelectedVersion is not { } row || _busy != Operation.None) return;
        try
        {
            var uri = await Task.Run(() => _catalog.PageUri(row.Choice.File, row.Profile));
            if (uri != null) _catalog.OpenPage(uri);
            else Notify(UiText.VWebFail, true);
        }
        catch (Exception ex) { Failure(ex, UiText.VWebFail); }
    }

    private async void SaveQueueToLibrary(object? sender, RoutedEventArgs e)
    {
        if (_report is not { CanImport: true } report) return;
        await AddToVersionsAsync(_files.ToArray(), report);
    }

    private async Task AddToVersionsAsync(string[] paths, ReviewReport? report = null, VersionRow? from = null)
    {
        if (_catalog == null || paths.Length == 0 || _busy != Operation.None || ConfirmPanel.IsVisible) return;
        if (paths.Length > ArchiveReview.MaxCount) { Notify(UiText.TooMany, true); return; }
        ModRelease[] additions = [];
        await Run(Operation.Versions, UiText.Verifying, async token =>
        {
            var progress = new Progress<int>(i =>
            {
                if (_busy != Operation.Versions || _cancellation?.Token != token) return;
                BusyText.Text = i >= paths.Length ? UiText.ComparingFiles :
                    string.Format(UiText.CheckingFile, i + 1, paths.Length, Path.GetFileName(paths[i]));
            });
            try
            {
                additions = await Task.Run(() => _catalog.AddArchivesAsync(paths, token, progress, report, from?.Choice.Download), token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Failure(ex, ex is VersionMismatchException ? UiText.VWrongDownload : report == null ? UiText.VBadArchive : UiText.Changed);
                if (_tab == Tab.Versions) await ReloadVersionsAsync(token);
                return;
            }
            ChangeTab(Tab.Versions, reload: false);
            _versionFilter = "all";
            VersionSearch.Text = "";
            await ReloadVersionsAsync(token, from?.Choice.File.Id.Value ?? additions.FirstOrDefault()?.Id.Value);
            Notify(string.Format(UiText.VAddedCount, additions.Length));
        });

        if (from == null || additions.Length != 1) return;
        var current = _versions.FirstOrDefault(x => x.Choice.File.Id == from.Choice.File.Id);
        var saved = additions[0];
        var linked = from.Choice.Download is { } expected && saved.MetadataId == expected.Id;
        if (current == null || !current.Installed || current.Locked || current.Profile != from.Profile ||
            (!linked && !saved.IsUpgradeOf(current.Choice.File)) || saved.IsInstalled(current.Profile))
        {
            Notify(UiText.VNoUpdate, true);
            return;
        }
        AskUpdate(current, new ModChoice(current.Choice.File, saved, linked ? from.Choice.Download : null));
    }

    private async void ChooseUpdateFile(object? sender, RoutedEventArgs e)
    {
        var row = (sender as Button)?.DataContext as VersionRow ?? SelectedVersion;
        if (row is not { CanChooseFile: true } || Host == null || _busy != Operation.None) return;
        VersionList.SelectedItem = row;
        try
        {
            var selection = await Host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiText.VUpdateFromFile,
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(UiText.ArchiveFilter) { Patterns = ["*.zip", "*.7z"] }],
            });
            if (selection.Count == 1 && selection[0].TryGetLocalPath() is { } path)
                await AddToVersionsAsync([path], from: row);
        }
        catch (Exception ex) { Failure(ex, UiText.VBadArchive); }
    }

    private async void ChooseCover(object? sender, RoutedEventArgs e)
    {
        if (_artwork == null || SelectedVersion is not { } row || Host == null || _busy != Operation.None) return;
        try
        {
            var selection = await Host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiText.VCover,
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(UiText.VImages) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"] }],
            });
            if (selection.Count != 1) return;
            await Run(Operation.Versions, UiText.VLoading, async token =>
            {
                try
                {
                    await using var source = await selection[0].OpenReadAsync();
                    await Task.Run(() => _artwork.SaveAsync(row.Choice.File.Info, source, token), token);
                }
                catch (Exception ex) { Failure(ex, UiText.VCoverFail); return; }
                await ReloadVersionsAsync(token, row.Choice.File.Id.Value);
                Notify(UiText.VCoverOk);
            });
        }
        catch (Exception ex) { Failure(ex, UiText.VCoverFail); }
    }
}
