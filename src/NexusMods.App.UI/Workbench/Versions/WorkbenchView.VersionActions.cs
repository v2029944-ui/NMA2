using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.Logging;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

public partial class WorkbenchView
{
    private void AskVersions(string title, string description, string button, bool offerCleanup, Func<bool, Task> confirm)
    {
        if (ConfirmPanel.IsVisible || _busy != Operation.None) return;
        Ask(Operation.Versions, null, title, description, button, null);
        RemovePreviousVersion.IsVisible = offerCleanup;
        _versionConfirmation = confirm;
    }

    private void RequestUpdate(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: VersionRow { HasUpdate: true } row }) return;
        VersionList.SelectedItem = row;
        AskUpdate(row, row.Choice);
    }

    private void AskUpdate(VersionRow row, ModChoice choice)
    {
        if (_catalog == null || row.Profile != Selected?.Id || !choice.HasUpdate) return;
        AskBatch([choice]);
    }

    private void RequestAllUpdates(object? sender, RoutedEventArgs e) =>
        AskBatch(_filteredVersions.Where(row => row.HasUpdate && row.Choice.Installations.Any())
            .Select(row => row.Choice));

    private void AskBatch(IEnumerable<ModChoice> requested, bool? cleanByDefault = null, PendingBatch? resume = null)
    {
        if (_catalog == null || _busy != Operation.None || ConfirmPanel.IsVisible) return;
        var review = VersionCatalog.Review(requested, _versions.Select(x => x.Choice), _catalog.Relations());
        var choices = review.Choices;
        if (choices.Length == 0)
        {
            Notify(review.Notes.Length == 0 ? UiText.VChanged : string.Join("\n", review.Notes.Take(3)), true);
            return;
        }
        if (choices.SelectMany(c => c.Installations.Select(i => (i.Profile, i.Parent, c.Target)))
            .GroupBy(x => x).Any(g => g.Count() > 1)) { Notify(UiText.VQueueConflict, true); return; }
        var preferences = _settings?.Current ?? new UpdatePreferences();
        var profiles = choices.SelectMany(x => x.Installations).DistinctBy(u => u.Profile).ToArray();
        var snapshot = (resume?.Snapshot ?? preferences.Snapshot) && profiles.Length != 0;
        var eligible = choices.Any(x => x.CanReleaseAfterUpdate && (!snapshot || !x.Installations.Any()));
        var lines = choices.Select(x =>
        {
            var label = x.Next?.FileName ?? x.Download?.Name;
            var names = string.Join(", ", x.Installations.DistinctBy(i => i.Profile).Select(i => i.Name));
            var title = choices.Length == 1 ? "" : $"{x.File.Info.Name}   ·   ";
            return $"{title}{x.File.Info.Version}   →   {x.NextVersion}\n{label}" +
                (choices.Length > 1 && names.Length > 0 ? $"\n{names}" : "");
        });
        var scope = profiles.Length == 0 ? UiText.VLibraryOnly :
            string.Format(UiText.VApplyInfo, profiles.Length, string.Join(", ", profiles.Select(x => x.Name)));
        var message = $"{scope}\n\n{string.Join("\n\n", lines)}";
        if (review.Notes.Length != 0) message = string.Join("\n", review.Notes) + "\n\n" + message;
        if (snapshot) message += $"\n\n{UiText.VBackupInfo}";
        if (choices.Any(x => !x.CanReleaseAfterUpdate)) message += $"\n\n{UiText.VProtected}";
        if (!_catalog.DirectDownload && choices.Any(x => x.Next == null))
            message += "\n\n" + (_catalog.SignedIn ? UiText.VQueueFree : UiText.VQueueManual);
        var targetCount = choices.DistinctBy(x => x.Target).Count();
        var title = targetCount == 1 ? string.Format(UiText.VConfirmUpdate, choices[0].File.Info.Name) : UiText.VConfirmMany;
        var button = profiles.Length == 0 ? UiText.VDownload : targetCount == 1 ? UiText.VUpdate : UiText.VUpdateAll;
        var selected = Selected?.Id;
        var canKeep = eligible && !snapshot && profiles.Length != 0;
        AskVersions(title, message, button, eligible, remove =>
            UpdateVersionsAsync(choices, remove, snapshot, new BatchOptions(selected,
                canKeep && remove && RetainPreviousVersion.IsChecked == true,
                resume?.RepeatChoices ?? !preferences.AskForComponents, review.Rules, resume?.Id)));
        RemovePreviousVersion.IsChecked = eligible && (resume?.Remove ?? cleanByDefault ?? preferences.RemoveOld);
        RetainPreviousVersion.IsVisible = canKeep;
        RetainPreviousVersion.IsChecked = resume?.Retain ?? preferences.KeepRollback;
    }

    private bool _awaitingDownload;
    private Action<string>? _pendingArchive;
    private int _downloadSequence;

    private async void SelectPendingArchive(object? sender, RoutedEventArgs e)
    {
        if (_pendingArchive is not { } accept || Host == null) return;
        try
        {
            var selection = await Host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiText.VUpdateFromFile,
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(UiText.ArchiveFilter) { Patterns = ["*.zip", "*.7z"] }],
            });
            if (_pendingArchive == accept && selection.Count == 1 && selection[0].TryGetLocalPath() is { } path)
                accept(path);
        }
        catch (Exception ex) { Failure(ex, UiText.VBadArchive); }
    }

    private async Task<ModRelease> DownloadVersionAsync(NexusModsFileMetadata.ReadOnly remote,
        int number, int count, CancellationToken token)
    {
        _awaitingDownload = true;
        var sequence = ++_downloadSequence;
        CancelButton.Content = UiText.RPause;
        CancelButton.IsVisible = true;
        var label = $"{number}/{count} · {string.Format(UiText.VDownloading, remote.Name)}";
        BusyText.Text = label;
        var progress = new Progress<(long Bytes, long Total)>(state =>
        {
            if (!_awaitingDownload || sequence != _downloadSequence || _cancellation?.Token != token || token.IsCancellationRequested) return;
            BusyProgress.IsIndeterminate = state.Total <= 0;
            if (state.Total > 0) BusyProgress.Value = Math.Clamp(100.0 * state.Bytes / state.Total, 0, 100);
            var bytes = ArchiveRow.FormatSize(state.Bytes);
            if (state.Total > 0) bytes += " / " + ArchiveRow.FormatSize(state.Total);
            BusyText.Text = $"{label}   {bytes}";
        });
        try
        {
            return await _catalog!.FetchAsync(remote, token, progress, accept =>
            {
                _pendingArchive = accept;
                PendingArchiveButton.IsVisible = accept != null;
                BusyText.Text = accept == null ? label :
                    string.Format(_catalog.SignedIn ? UiText.VQueueWait : UiText.VQueueArchive, number, count, remote.Name);
            });
        }
        finally
        {
            _pendingArchive = null;
            PendingArchiveButton.IsVisible = false;
            _awaitingDownload = false;
            CancelButton.IsVisible = false;
            CancelButton.Content = UiText.Cancel;
            BusyProgress.IsIndeterminate = true;
            BusyText.Text = UiText.VBusy;
        }
    }

    private Task UpdateVersionsAsync(ModChoice[] choices, bool remove, bool snapshot, BatchOptions options) =>
        Run(Operation.Versions, UiText.VBusy, async token =>
    {
        var selected = options.Profile;
        if (_catalog == null || selected != Selected?.Id) { Notify(UiText.VChanged, true); return; }
        var focus = choices[0].File.Id;
        try
        {
            var result = await _catalog.UpdateBatchAsync(choices, remove, snapshot, token, DownloadVersionAsync,
                () => BusyText.Text = UiText.VQueueInstalling, options);
            focus = result.First.Id;
            string message;
            if (result.Profiles == 0)
                message = result.Removed > 0 ? UiText.VLibraryCleaned : UiText.VFileStored;
            else if (choices.Length == 1 && result.Profiles == 1)
            {
                var format = result.Removed == 1 ? UiText.VUpdateCleaned :
                    remove || snapshot ? UiText.VUpdatePart : UiText.VUpdateSuccess;
                message = string.Format(format, result.First.Info.Version);
            }
            else message = string.Format(UiText.VQueueFinish, result.Targets, result.Profiles, result.Removed);
            if (result.Reserved > 0) message += " " + UiText.RRetained;
            if (result.CleanupFailed) message += " " + UiText.VKeptOnError;
            Notify(message, result.CleanupFailed);
            _tool = VersionTool.None;
            _versionFilter = "all";
            VersionSearch.Text = "";
        }
        catch (OperationCanceledException)
        {
            Notify(_catalog.Pending().Any(p => p.Items.Any(i => i.Source == choices[0].File.Key)) ?
                UiText.RPaused : UiText.VQueueCancel);
        }
        catch (Exception ex)
        {
            _log?.LogWarning("Update preparation failed ({Type})", ex.GetType().Name);
            Notify(ex switch
            {
                TimeoutException => UiText.VQueueTimedOut,
                InvalidBrowserLinkException => UiText.VQueueBadLink,
                VersionMismatchException => UiText.VWrongDownload,
                InvalidOperationException => UiText.VChanged,
                _ => UiText.VQueueFail,
            }, true);
        }
        // Completed downloads are useful even if a later item was cancelled.
        RefreshProfiles(selected);
        await ReloadVersionsAsync(CancellationToken.None, focus.Value);
    });

    private void AskCleanup(object? sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, CleanVersionsButton)) ConfirmCleanup(null);
        else if (sender is Button { DataContext: VersionRow row }) ConfirmCleanup(row);
    }

    private void ConfirmCleanup(VersionRow? single)
    {
        if (_catalog == null || _busy != Operation.None) return;
        if (single is { CanRemove: false }) return;
        var rows = single == null ? _filteredVersions.Where(x => x.CanRemove).ToArray() : [single];
        if (rows.Length == 0) { Notify(UiText.VNoVersions); return; }
        if (single != null) VersionList.SelectedItem = single;
        var items = rows.Select(r => r.Choice).ToArray();
        var title = single == null ? UiText.VConfirmDelete : string.Format(UiText.VCleanItem, single.Name, single.Version);
        var total = ArchiveRow.FormatSize(items.Sum(x => x.File.Bytes));
        var names = string.Join(Environment.NewLine, rows.Select(x => $"•  {x.File}   ·   {x.Version}   ·   {x.Size}"));
        var info = $"{UiText.VDeleteDesc}\n\n{string.Format(UiText.VSelected, rows.Length, total)}\n{names}";
        AskVersions(title, info, UiText.Delete, false, _ => Run(Operation.Versions, UiText.VRemoving, async token =>
        {
            try
            {
                var removed = await Task.Run(() => _catalog.RemoveOldAsync(items, token), token);
                var result = string.Format(UiText.VDeleteDone, removed);
                Notify(removed == items.Length ? result : $"{result}. {UiText.VChanged}", removed != items.Length);
            }
            catch (Exception ex) { Failure(ex, UiText.VChanged); }
            await ReloadVersionsAsync(token, single?.Choice.Next?.Id.Value);
        }));
    }
}
