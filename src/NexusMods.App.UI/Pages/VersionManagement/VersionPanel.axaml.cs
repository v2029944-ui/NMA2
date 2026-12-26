using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.App.UI.Windows;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed partial class VersionPanel : ArchiveInputPanel, IDisposable
{
    private ModArtwork? _artwork;
    private UpdateSettings? _settings;
    internal bool PreviewOpen => PreviewPanel.IsVisible;
    internal bool AwaitingDownload => _awaitingDownload;

    private readonly ReadIndicator _previewProgress;

    private IDb ArchiveDb => Page.Services.GetRequiredService<IConnection>().Db;

    private bool HasVersionAccess(VersionRow row) =>
        !row.IsReadOnly && row.Profile == Page.Selected?.Id && ArchiveDb.CanEditArchive(row.Choice.File.Id);

    private bool CanEditVersion(VersionRow row) => _versions.Contains(row) && HasVersionAccess(row);

    // Keyboard review follows the focused list after a rebind. Only a current
    // catalog row can authorize the action when the user confirms.
    private bool CanReviewVersion(VersionRow row) =>
        (row == SelectedVersion || _versions.Contains(row)) && HasVersionAccess(row);

    // A relation, transfer or rollback can refer to files outside the active profile.
    private Func<ulong, bool> ArchiveAccess()
    {
        var db = ArchiveDb;
        var blocked = _versions.Where(row => row.IsReadOnly).Select(row => row.Choice.File.Key).ToHashSet();
        return key => !blocked.Contains(key) && db.CanEditArchive(LibraryItemId.From(EntityId.From(key)));
    }

    public VersionPanel()
    {
        InitializeComponent();
        _previewProgress = new ReadIndicator(PreviewLoading);
    }

    internal override void OnAttached()
    {
        base.OnAttached();
        _settings = UpdateSettings.For(Page.Services);
        _artwork = ModArtwork.For(Page.Services);
        PageLayers.Children.Remove(PreviewPanel);
        Page.OverlayLayer.Children.Add(PreviewPanel);
    }

    public void Dispose()
    {
        StopPreviews();
        if (Ready) Page.OverlayLayer.Children.Remove(PreviewPanel);
    }

    internal override void Leave() => ClearResults();

    private void ClearResults()
    {
        _readGeneration++;
        StopPreviews();
        TransferCount.IsVisible = VersionSummary.IsVisible = VersionResults.IsVisible = false;
        VersionList.ItemsSource = null;
        _versions = [];
        _filteredVersions = [];
    }

    internal override void UpdateState(bool idle)
    {
        if (VersionResults.IsVisible && _resultsProfile != Page.Selected?.Id) ClearResults();
        VersionsView.IsVisible = _tool == VersionTool.None;
        VersionTools.IsVisible = _tool != VersionTool.None;
        VersionTools.IsEnabled = VersionsView.IsEnabled = idle;
    }

    internal void Resize(double width)
    {
        VersionSearch.Watermark = width < 800 ? UiText.RSearchShort : UiText.VSearch;
        StackColumns(ModLeft, ModRight, width);
    }

    internal void ResetTool() => _tool = VersionTool.None;
    internal void Refresh() => UiOperation.Run(this, () => ReadVersionsAsync());
    internal void AccountChanged()
    {
        if (CanRefreshVersionList) Refresh();
    }

    internal bool GoBack()
    {
        if (_tool == VersionTool.None) return false;
        BackToVersions(this, new RoutedEventArgs());
        return true;
    }

    internal void ArchivesExpired()
    {
        if (Page.CanLeave && _tool == VersionTool.History) ShowActivity();
    }

    internal Task UpdateVersionListAsync(CancellationToken token) =>
        CanRefreshVersionList ? ReloadVersionsAsync(token, background: true) : Task.CompletedTask;

    private CancellationTokenSource? _previews;
    private long _readGeneration;
    private LoadoutId? _resultsProfile;
    private VersionRow[] _versions = [];
    private VersionRow[] _filteredVersions = [];
    private string _appliedVersionQuery = "";
    private string VersionQuery => VersionSearch.Text?.Trim() ?? "";
    private string _versionFilter = "all";

    private VersionRow? SelectedVersion => VersionList.SelectedItem as VersionRow;

    internal void OpenVersions(EntityId? item = null, VersionHint? offer = null)
    {
        if (!Page.CanLeave) return;
        _tool = VersionTool.None;
        _versionFilter = "all";
        VersionSearch.Text = "";
        Page.UpdateControls();
        UiOperation.Run(this, () => ReadOfferAsync(item, offer));
    }

    internal void ReviewLibraryUpdates(LoadoutId profile, IReadOnlySet<(EntityId File, EntityId Target)>? offers) => UiOperation.Run(this, async () =>
    {
        if (Page.Busy != Operation.None || Page.DialogOpen) return;
        _tool = VersionTool.None;
        _versionFilter = "updates";
        VersionSearch.Text = "";
        Page.UpdateControls();
        if (!await ReadVersionsAsync().ConfigureAwait(true) || Page.Selected?.Id != profile) return;
        var choices = _versions.Where(x => x.HasUpdate).Select(x => x.Choice).Where(c =>
            offers == null ? c.Installations.Any() : c.File.MetadataId is { } file &&
            (c.Next?.MetadataId ?? c.Download?.Id) is { } target && offers.Contains((file, target))).ToArray();
        AskBatch(choices);
    });

    internal void ShowAddedVersions(EntityId item, int count) => UiOperation.Run(this, async () =>
    {
        if (!Page.CanLeave) return;
        _versionFilter = "all";
        VersionSearch.Text = "";
        if (await ReadVersionsAsync(item).ConfigureAwait(true))
            Page.Notify(UiMessage.Format(UiText.VAddedCount, count));
    });

    internal void ShowReleaseNotes(EntityId item) => UiOperation.Run(this, async () =>
    {
        if (!Page.CanLeave) return;
        _tool = VersionTool.None;
        _versionFilter = "all";
        VersionSearch.Text = "";
        if (!await ReadVersionsAsync(item).ConfigureAwait(true)) return;
        var row = _versions.FirstOrDefault(r => r.Choice.File.Id.Value == item)
                  ?? _versions.FirstOrDefault(r => r.Choice.File.PageId == item && r.HasUpdate)
                  ?? _versions.FirstOrDefault(r => r.Choice.File.PageId == item);
        if (row?.Choice.File.PageId == null || row.Profile != Page.Selected?.Id)
        {
            Page.Notify(UiText.VChanged, true);
            return;
        }
        VersionList.SelectedItem = row;
        OpenModDetails(this, new RoutedEventArgs());
        if (DetailRow != row) return;
        ReleaseNotesCard.BringIntoView();
        LoadReleaseNotes(this, new RoutedEventArgs());
    });

    private async Task ReadOfferAsync(EntityId? item, VersionHint? offer)
    {
        if (!await ReadVersionsAsync(item).ConfigureAwait(true) || offer == null || SelectedVersion is not { } row) return;
        // A stale button must never substitute a different update or expand into bulk cleanup.
        if (row.Choice.File.Id.Value != offer.File || !string.Equals(row.Choice.NextVersion, offer.Target, StringComparison.Ordinal) ||
            !string.Equals(row.Choice.File.Info.Version, offer.Current, StringComparison.Ordinal) || row.Profile != Page.Selected?.Id)
        {
            Page.Notify(UiText.VChanged, true);
            return;
        }
        if (offer.Update && row.HasUpdate) AskUpdate(row, row.Choice);
        else if (!offer.Update && row.CanRemove) ConfirmCleanup(row);
    }

    private void StopPreviews()
    {
        HidePreview(restoreFocus: false);
        _previews?.Cancel();
        _previews?.Dispose();
        _previews = null;
    }

    private async Task<bool> ReadVersionsAsync(EntityId? item = null)
    {
        // A request from another page can open a dialog or publish a notice after the read.
        // Only continue if this request actually populated the current list.
        long? applied = null;
        await Page.RunAsync(Operation.ReadVersions, UiText.VLoading, async token =>
        {
            applied = await ReloadVersionsAsync(token, item).ConfigureAwait(true);
        }, opening: _tool == VersionTool.None && !VersionResults.IsVisible).ConfigureAwait(true);
        return applied == _readGeneration && !Page.NoticePanel.IsVisible;
    }

    private bool CanRefreshVersionList =>
        Page.Host != null && _tool == VersionTool.None && Page.Busy == Operation.None && !Page.DialogOpen;

    internal async Task<long?> ReloadVersionsAsync(CancellationToken token, EntityId? item = null, bool background = false)
    {
        if (_artwork == null) return null;
        var generation = background ? _readGeneration : ++_readGeneration;
        var previous = _versions;
        var profile = Page.Selected?.Id;
        var entries = await Task.Run(() => Catalog.ReadAsync(profile, token), token).ConfigureAwait(true);
        token.ThrowIfCancellationRequested();
        if (Page.Parent == null || generation != _readGeneration || Page.Selected?.Id != profile) return null;
        // A foreground read takes precedence, even if it was cancelled or failed.
        if (background && (!CanRefreshVersionList || _versions != previous)) return null;
        StopPreviews();
        _previews = new CancellationTokenSource();
        _versions = entries.Select(x => new VersionRow(x, profile, _artwork, Catalog.DirectDownload, _previews.Token)).ToArray();
        _resultsProfile = profile;
        FilterVersions(item);
        VersionSummary.IsVisible = VersionResults.IsVisible = true;
        var transfers = Catalog.Pending().Length;
        TransferCount.IsVisible = transfers != 0;
        TransferCount.Text = transfers.ToString();
        RefreshTools();
        return generation;
    }

    private void VersionSearchChanged(object? sender, TextChangedEventArgs e) => ApplyVersionSearch();

    private void ApplyVersionSearch()
    {
        if (!string.Equals(VersionQuery, _appliedVersionQuery, StringComparison.Ordinal)) FilterVersions();
    }

    private void SetVersionFilter(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string filter }) return;
        _versionFilter = filter;
        FilterVersions();
    }

    internal void FocusCurrentVersion()
    {
        if (!VersionsView.IsVisible) return;
        if (SelectedVersion == null)
        {
            VersionSearch.Focus(NavigationMethod.Tab);
            return;
        }

        VersionList.ScrollIntoView(SelectedVersion);
        VersionList.UpdateLayout();
        var control = VersionList.ContainerFromItem(SelectedVersion);
        if (control?.Focus(NavigationMethod.Tab) != true) VersionList.Focus(NavigationMethod.Tab);
    }

    // Keep the next surviving row from the old order, even if the new list has been resorted.
    internal static VersionRow? SurvivingNeighbour(VersionRow[]? previous, int index, VersionRow[] current)
    {
        if (current.Length == 0) return null;
        if (previous is null || index < 0 || index >= previous.Length) return current[0];
        var remaining = current.ToDictionary(row => row.Choice.File.Id);
        for (var i = index + 1; i < previous.Length; i++)
            if (remaining.TryGetValue(previous[i].Choice.File.Id, out var next)) return next;
        for (var i = index - 1; i >= 0; i--)
            if (remaining.TryGetValue(previous[i].Choice.File.Id, out var prior)) return prior;
        return current[0];
    }

    private static bool MatchesSearch(VersionRow row, string[] terms)
    {
        foreach (var term in terms)
        {
            if (!row.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !row.File.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !row.Version.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !row.Target.Contains(term, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private void FilterVersions(EntityId? item = null)
    {
        if (!Ready) return;
        var selection = item ?? SelectedVersion?.Choice.File.Id.Value;
        var query = VersionQuery;
        _appliedVersionQuery = query;
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var matches = _versions.Where(row => MatchesSearch(row, terms)).ToArray();
        VAll.Content = UiMessage.Format(UiText.VCount, matches.Length);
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
        // A single row already includes every profile using an older release of its target.
        var updates = VersionCatalog.InstalledTargets(_filteredVersions.Select(row => row.Choice)).Count;
        UpdateAllButton.IsVisible = updates > 1;
        UpdateAllLabel.Text = $"{UiText.VUpdateAll} · {updates}";
        CleanVersionsButton.IsVisible = count > 1;
        CleanVersionsLabel.Text = $"{UiText.VClean} · {count}";
        var previous = VersionList.ItemsSource as VersionRow[];
        var previousIndex = VersionList.SelectedIndex;
        var restore = VersionList.IsKeyboardFocusWithin;
        VersionList.ItemsSource = _filteredVersions;
        var selected = selection.HasValue ? _filteredVersions.FirstOrDefault(r =>
            r.Choice.File.Id.Value == selection || r.Choice.File.PageId == selection ||
            r.Choice.File.MetadataId == selection || r.Choice.File.Uses.Any(u => u.Group.Value == selection)) : null;
        VersionList.SelectedItem = selected ?? SurvivingNeighbour(previous, previousIndex, _filteredVersions);
        if (restore) FocusCurrentVersion();
        else if (selected != null) VersionList.ScrollIntoView(selected);
        VersionEmpty.IsVisible = _filteredVersions.Length == 0;
        VersionHeaders.IsVisible = !VersionEmpty.IsVisible;
        var empty = _versions.Length == 0;
        VersionEmptyTitle.Text = empty ? UiText.VEmpty : _versionFilter == "older" && query.Length == 0 ?
            UiText.VNoVersions : UiText.VEmptyFilter;
        VersionEmptyHint.IsVisible = empty;
    }

    private void VisitModPage(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (DetailRow is not { } row || Page.Busy != Operation.None || Page.DialogOpen) return;
        try
        {
            var uri = await Task.Run(() => Catalog.PageUri(row.Choice.File, row.Profile)).ConfigureAwait(true);
            if (uri != null) Catalog.OpenPage(uri);
            else Page.Notify(UiText.VWebFail, true);
        }
        catch (Exception ex) when (SupportDialog.CanReport(ex)) { Page.Failure(ex, UiText.VWebFail); }
    });

    internal override Task ReceiveAsync(string[] paths) => AddToVersionsAsync(paths);

    internal async Task ShowAdditionsAsync(VersionRow? from, ModRelease[] additions, CancellationToken token)
    {
        _tool = VersionTool.None;
        _versionFilter = "all";
        VersionSearch.Text = "";
        await ReloadVersionsAsync(token, from?.Choice.File.Id.Value ?? additions.FirstOrDefault()?.Id.Value).ConfigureAwait(true);
    }

    internal void OfferReplacement(VersionRow from, ModRelease saved)
    {
        var current = _versions.FirstOrDefault(x => x.Choice.File.Id == from.Choice.File.Id);
        var linked = from.Choice.Download is { } expected && saved.MetadataId == expected.Id;
        if (from.IsReadOnly || saved.IsReadOnly || current == null || !current.Installed || current.Locked || current.Profile != from.Profile ||
            (!linked && !saved.IsUpgradeOf(current.Choice.File)) || saved.IsInstalled(current.Profile))
        {
            Page.Notify(UiText.VNoUpdate, true);
            return;
        }
        AskUpdate(current, new ModChoice(current.Choice.File, saved, linked ? from.Choice.Download : null));
    }

    private void ChooseUpdateFile(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        var row = sender == ChooseFileButton ? DetailRow : (sender as Button)?.DataContext as VersionRow;
        if (row is not { CanChooseFile: true } || Page.Host == null || Page.Busy != Operation.None || Page.DialogOpen || !CanEditVersion(row)) return;
        VersionList.SelectedItem = row;
        try
        {
            var selection = await Page.Host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiText.VUpdateFromFile,
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(UiText.ArchiveFilter) { Patterns = ["*.zip", "*.7z"] }],
            }).ConfigureAwait(true);
            if (selection.Count == 1 && selection[0].TryGetLocalPath() is { } path && CanEditVersion(row))
                await AddToVersionsAsync([path], from: row).ConfigureAwait(true);
        }
        catch (Exception ex) when (SupportDialog.CanReport(ex)) { Page.Failure(ex, UiText.VBadArchive); }
    });
}
