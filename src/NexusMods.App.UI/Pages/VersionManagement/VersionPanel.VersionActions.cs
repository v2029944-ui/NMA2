using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.App.UI.Pages.VersionManagement;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Sdk.Localization;
using NexusMods.App.UI.Windows;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed partial class VersionPanel
{
    private void AskVersions(string title, string description, string button, bool offerCleanup, Func<bool, Task> confirm)
    {
        if (Page.DialogOpen || Page.Busy != Operation.None) return;
        Page.Ask(title, description, button, (_, remove) => confirm(remove));
        Page.RemovePreviousVersion.IsVisible = offerCleanup;
    }

    private void RequestUpdate(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: VersionRow { HasUpdate: true } row }) return;
        VersionList.SelectedItem = row;
        AskUpdate(row, row.Choice);
    }

    private void AskUpdate(VersionRow row, ModChoice choice)
    {
        if (!choice.HasUpdate || !CanReviewVersion(row)) return;
        AskBatch([choice], source: row);
    }

    private bool CanConfirmVersion(VersionRow? source)
    {
        if (source == null || CanEditVersion(source)) return true;
        Page.Notify(UiText.VChanged, true);
        return false;
    }

    private void RequestAllUpdates(object? sender, RoutedEventArgs e)
    {
        ApplyVersionSearch();
        AskBatch(_filteredVersions.Where(row => row.HasUpdate && row.Choice.Installations.Any())
            .Select(row => row.Choice));
    }

    private void AskBatch(IEnumerable<ModChoice> requested, PendingBatch? resume = null, bool changed = false, VersionRow? source = null)
    {
        if (Page.Busy != Operation.None || Page.DialogOpen) return;
        var roots = requested.ToArray();
        var review = Catalog.Preview(roots, _versions.Select(x => x.Choice));
        if (review.Choices.Length == 0)
        {
            Page.Notify(review.Notes.Count == 0 ? UiText.VChanged : string.Join("\n", review.Notes.Take(3)), true);
            return;
        }

        var plan = new BatchPlan(review, roots, _settings?.Current ?? new UpdatePreferences(), resume);
        if (plan.HasConflict) { Page.Notify(UiText.VQueueConflict, true); return; }
        var message = BatchSummary.Describe(plan, changed, Catalog.DirectDownload, Catalog.SignedIn);
        var title = plan.Targets == 1 ? UiMessage.Format(UiText.VConfirmUpdate, review.Choices[0].File.Info.Name) : UiText.VConfirmMany;
        var button = plan.Profiles.Length == 0 ? UiText.VDownload : plan.Targets == 1 ? UiText.VUpdate : UiText.VUpdateAll;
        var selected = Page.Selected?.Id;
        AskVersions(title, message, button, plan.AllowCleanup, async remove =>
        {
            if (!CanConfirmVersion(source)) return;
            var options = plan.Options(selected, remove, Page.RetainPreviousVersion.IsChecked == true);
            var stale = false;
            await UpdateVersionsAsync(review.Choices, remove, plan.Snapshot, options, () => stale = true).ConfigureAwait(true);
            if (!stale || Page.Host == null) return;
            if (resume != null)
            {
                Page.Notify(UiText.RQueueChanged, true);
                return;
            }
            AskBatch(_versions.Select(row => row.Choice).Where(choice => plan.Requested.Contains(choice.File.Id)), changed: true);
        });
        Page.RemovePreviousVersion.IsChecked = plan.RemoveByDefault;
        Page.RetainPreviousVersion.IsVisible = plan.AllowRollback;
        Page.RetainPreviousVersion.IsChecked = plan.RetainByDefault;
    }

    private bool _awaitingDownload;
    private Action<string, string?>? _pendingArchive;
    private BrowserArchive? _candidate;
    private NexusModsFileMetadata.ReadOnly? _waitingFor;
    private int _downloadSequence;

    private void ShowPending(Action<string, string?>? accept, NexusModsFileMetadata.ReadOnly? remote)
    {
        _pendingArchive = accept;
        _waitingFor = remote;
        _candidate = null;
        Page.PendingArchiveButton.IsVisible = accept != null;
        Page.PendingFolderButton.IsVisible = accept != null && remote is { } file && file.Size.HasValue && file.Size.Value.Value > 0;
        Page.PendingFolderButton.Content = UiText.VSearchFolder;
        Page.PendingFolderButton.IsEnabled = true;
        Page.PendingMatchText.Text = null;
        Page.PendingMatchText.IsVisible = false;
    }

    internal void SearchPendingFolder() => UiOperation.Run(this, async () =>
    {
        if (_pendingArchive is not { } accept || _waitingFor is not { } remote || Page.Host == null ||
            Page.CurrentToken is not { } token || token.IsCancellationRequested || !remote.Size.HasValue) return;
        if (_candidate is { } found)
        {
            accept(found.FullPath, found.Fingerprint);
            return;
        }
        Page.PendingFolderButton.IsEnabled = false;
        try
        {
            var selected = await Page.Host.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = UiText.VSearchFolder,
                AllowMultiple = false,
            }).ConfigureAwait(true);
            if (_pendingArchive != accept || selected.Count != 1 || selected[0].TryGetLocalPath() is not { } folder) return;
            var match = await Task.Run(() => BrowserArchive.FindAsync(folder, remote.ModPage.Uid.ModId.Value,
                remote.Name, remote.Version, checked((long)remote.Size.Value.Value), token), token).ConfigureAwait(true);
            if (_pendingArchive != accept || token.IsCancellationRequested) return;
            _candidate = match;
            Page.PendingMatchText.Text = match == null ? UiText.VChooseMatch :
                $"{System.IO.Path.GetFileName(match.FullPath)} · {remote.Version} · {ArchiveSize.Format((long)remote.Size.Value.Value)} · {UiText.VSourceUnavailable}";
            Page.PendingMatchText.IsVisible = true;
            if (match != null) Page.PendingFolderButton.Content = UiText.VUseCandidate;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex) when (SupportDialog.CanReport(ex))
        {
            if (_pendingArchive == accept) Page.Failure(ex, UiText.VBadArchive);
        }
        finally
        {
            if (_pendingArchive == accept) Page.PendingFolderButton.IsEnabled = true;
        }
    });

    internal void SelectPendingArchive(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (_pendingArchive is not { } accept || Page.Host == null) return;
        try
        {
            var selection = await Page.Host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiText.VUpdateFromFile,
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(UiText.ArchiveFilter) { Patterns = ["*.zip", "*.7z"] }],
            }).ConfigureAwait(true);
            if (_pendingArchive == accept && selection.Count == 1 && selection[0].TryGetLocalPath() is { } path)
                accept(path, null);
        }
        catch (Exception ex) when (SupportDialog.CanReport(ex)) { Page.Failure(ex, UiText.VBadArchive); }
    });

    private async Task<ModRelease> DownloadVersionAsync(NexusModsFileMetadata.ReadOnly remote,
        int number, int count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _awaitingDownload = true;
        var sequence = ++_downloadSequence;
        Page.CancelButton.Content = UiText.RPause;
        Page.CancelButton.IsVisible = true;
        var label = $"{number}/{count} · {UiMessage.Format(UiText.VDownloading, remote.Name)}";
        Page.BusyText.Text = label;
        var progress = new Progress<(long Bytes, long Total)>(state =>
        {
            if (!_awaitingDownload || sequence != _downloadSequence || Page.CurrentToken != token || token.IsCancellationRequested) return;
            Page.BusyProgress.IsIndeterminate = state.Total <= 0;
            if (state.Total > 0) Page.BusyProgress.Value = Math.Clamp(100.0 * state.Bytes / state.Total, 0, 100);
            var bytes = ArchiveRow.FormatSize(state.Bytes);
            if (state.Total > 0) bytes += " / " + ArchiveRow.FormatSize(state.Total);
            Page.BusyText.Text = $"{label}   {bytes}";
        });
        try
        {
            return await Catalog.FetchAsync(remote, token, progress, accept => Dispatcher.UIThread.Post(() =>
            {
                if (!_awaitingDownload || sequence != _downloadSequence || Page.CurrentToken != token || token.IsCancellationRequested) return;
                ShowPending(accept, accept == null ? null : remote);
                Page.BusyText.Text = accept == null ? label :
                    UiMessage.Format(Catalog.SignedIn ? UiText.VQueueWait : UiText.VQueueArchive, number, count, remote.Name);
            })).ConfigureAwait(true);
        }
        finally
        {
            ShowPending(null, null);
            _awaitingDownload = false;
            Page.CancelButton.IsVisible = false;
            Page.CancelButton.Content = UiText.Cancel;
            Page.BusyProgress.IsIndeterminate = true;
            Page.BusyText.Text = UiText.VBusy;
        }
    }

    private Task UpdateVersionsAsync(ModChoice[] choices, bool remove, bool snapshot, BatchOptions options, Action stale) =>
        Page.RunAsync(Operation.Versions, UiText.VBusy, async token =>
    {
        var selected = options.Profile;
        if (selected != Page.Selected?.Id)
        {
            await ReloadVersionsAsync(token).ConfigureAwait(true);
            stale();
            return;
        }
        var focus = choices[0].File.Id;
        try
        {
            var result = await Catalog.UpdateBatchAsync(choices, remove, snapshot, token,
                (remote, number, count, ct) => Dispatcher.UIThread.InvokeAsync(() => DownloadVersionAsync(remote, number, count, ct)),
                () => Dispatcher.UIThread.Post(() =>
                {
                    if (Page.CurrentToken == token && !token.IsCancellationRequested) Page.BusyText.Text = UiText.VQueueInstalling;
                }), options).ConfigureAwait(true);
            focus = result.First.Id;
            Page.Notify(BatchSummary.Result(result, choices.Length == 1, remove || snapshot), result.CleanupFailed);
            _tool = VersionTool.None;
            _versionFilter = "all";
            VersionSearch.Text = "";
        }
        catch (SelectionChangedException)
        {
            Page.RefreshProfiles(selected);
            await ReloadVersionsAsync(token, focus.Value).ConfigureAwait(true);
            stale();
            return;
        }
        catch (OperationCanceledException)
        {
            Page.Notify(Catalog.Pending().Any(p => p.Items.Any(i => i.Source == choices[0].File.Key)) ?
                UiText.RPaused : UiText.VQueueCancel);
        }
        catch (Exception ex) when (SupportDialog.CanReport(ex))
        {
            LogUpdateFailure(Page.Log, ex.GetType().Name);
            Page.Notify(SupportDialog.FailureText(ex, UiText.VBusy, ex switch
            {
                TimeoutException => UiText.VQueueTimedOut,
                InvalidBrowserLinkException => UiText.VQueueBadLink,
                VersionMismatchException => UiText.VWrongDownload,
                InvalidOperationException => UiText.VChanged,
                _ => UiText.VQueueFail,
            }), true);
        }
        // Completed downloads are useful even if a later item was cancelled.
        Page.RefreshProfiles(selected);
        await ReloadVersionsAsync(CancellationToken.None, focus.Value).ConfigureAwait(true);
    });

    private void AskCleanup(object? sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, CleanVersionsButton)) ConfirmCleanup(null);
        else if (sender is Button { DataContext: VersionRow row }) ConfirmCleanup(row);
    }

    private void ConfirmCleanup(VersionRow? single, VersionRow[]? refreshed = null)
    {
        if (Page.Busy != Operation.None) return;
        if (single != null && (!single.CanRemove || !CanReviewVersion(single))) return;
        if (single == null) ApplyVersionSearch();
        var rows = refreshed ?? (single == null ? _filteredVersions.Where(x => x.CanRemove).ToArray() : [single]);
        if (rows.Length == 0) { Page.Notify(UiText.VNoVersions); return; }
        if (single != null) VersionList.SelectedItem = single;
        var items = rows.Select(r => r.Choice).ToArray();
        var title = single == null ? UiText.VConfirmDelete : UiMessage.Format(UiText.VCleanItem, single.Name, single.Version);
        var total = ArchiveRow.FormatSize(items.Sum(x => x.File.Bytes));
        var names = string.Join(Environment.NewLine, rows.Select(x => $"•  {x.File}   ·   {x.Version}   ·   {x.Size}"));
        var info = $"{UiText.VDeleteDesc}\n\n{UiMessage.Format(UiText.VSelected, rows.Length, total)}\n{names}";
        if (refreshed != null) info = UiText.ReviewChanges + "\n\n" + info;
        var profile = Page.Selected?.Id;
        AskVersions(title, info, UiText.Delete, false, async _ =>
        {
            if (!CanConfirmVersion(single)) return;
            var stale = false;
            await Page.RunAsync(Operation.Versions, UiText.VRemoving, async token =>
            {
                try
                {
                    if (profile != Page.Selected?.Id) throw new SelectionChangedException();
                    var removed = await Task.Run(() => Catalog.CleanConfirmedAsync(items, profile, token), token).ConfigureAwait(true);
                    Page.Notify(UiMessage.Format(UiText.VDeleteDone, removed));
                }
                catch (SelectionChangedException) { stale = true; }
                catch (InvalidOperationException ex) { Page.Failure(ex, UiText.VChanged); }
                await ReloadVersionsAsync(token, single?.Choice.Next?.Id.Value).ConfigureAwait(true);
            }).ConfigureAwait(true);
            if (!stale || Page.Host == null) return;
            var ids = items.Select(x => x.File.Id).ToHashSet();
            var remaining = _versions.Where(row => row.CanRemove && ids.Contains(row.Choice.File.Id)).ToArray();
            if (remaining.Length == 0) { Page.Notify(UiText.VChanged, true); return; }
            ConfirmCleanup(single != null ? remaining[0] : null, remaining);
        });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Update preparation failed ({Type})")]
    private static partial void LogUpdateFailure(ILogger logger, string type);
}
