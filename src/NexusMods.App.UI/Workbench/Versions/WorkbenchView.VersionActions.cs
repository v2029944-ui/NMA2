using Avalonia.Controls;
using Avalonia.Interactivity;
using Microsoft.Extensions.Logging;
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
        if (_catalog == null || row.Profile != Selected?.Id || !choice.HasUpdate(row.Profile)) return;
        if (choice.Next == null && choice.Download is { } web && !_catalog.DirectDownload)
        {
            try
            {
                _catalog.OpenDownload(web);
                Notify(row.Installed ? UiText.VManualHint : UiText.VManualAdd);
            }
            catch (Exception ex) { Failure(ex, UiText.VWebFail); }
            return;
        }

        var old = choice.File;
        var upgrade = row.Installed && Selected != null;
        var clean = upgrade && old.CanReleaseAfter(row.Profile);
        var change = upgrade ? string.Format(UiText.VApplyInfo, Selected!.Name) : UiText.VLibraryOnly;
        if (upgrade && !clean) change += $"\n\n{UiText.VProtected}\n{old.Usage}";
        var target = choice.Next?.FileName ?? choice.Download?.Name;
        var message = $"{row.Version}   →   {choice.NextVersion}\n{target}\n\n{change}";
        AskVersions(string.Format(UiText.VConfirmUpdate, row.Name), message, upgrade ? UiText.VUpdate : UiText.VDownload,
            clean, remove => UpdateVersionAsync(row, choice, remove));
    }

    private bool _awaitingDownload;

    private async Task<ModRelease> DownloadVersionAsync(NexusModsFileMetadata.ReadOnly remote,
        CancellationToken token)
    {
        _awaitingDownload = true;
        CancelButton.IsVisible = true;
        BusyText.Text = string.Format(UiText.VDownloading, remote.Name);
        var progress = new Progress<(long Bytes, long Total)>(state =>
        {
            if (!_awaitingDownload || _cancellation?.Token != token || token.IsCancellationRequested) return;
            BusyProgress.IsIndeterminate = state.Total <= 0;
            if (state.Total > 0) BusyProgress.Value = Math.Clamp(100.0 * state.Bytes / state.Total, 0, 100);
            var bytes = ArchiveRow.FormatSize(state.Bytes);
            if (state.Total > 0) bytes += " / " + ArchiveRow.FormatSize(state.Total);
            BusyText.Text = $"{string.Format(UiText.VDownloading, remote.Name)}   {bytes}";
        });
        try { return await _catalog!.DownloadAsync(remote, token, progress); }
        finally
        {
            _awaitingDownload = false;
            CancelButton.IsVisible = false;
            BusyProgress.IsIndeterminate = true;
            BusyText.Text = UiText.VBusy;
        }
    }

    private Task UpdateVersionAsync(VersionRow row, ModChoice choice, bool remove) =>
        Run(Operation.Versions, UiText.VBusy, async token =>
        {
            if (_catalog == null || row.Profile != Selected?.Id) { Notify(UiText.VChanged, true); return; }
            var file = choice.File;
            var next = choice.Next;
            try
            {
                if (next == null && choice.Download is { } remote)
                    next = await DownloadVersionAsync(remote, token);
                token.ThrowIfCancellationRequested();
                if (next == null) throw new InvalidOperationException("No target file");
                if (row.Installed && row.Profile is { } profile)
                {
                    var replacement = next;
                    await Task.Run(() => _catalog.UpdateAsync(file, replacement, profile, choice.Download, token), token);
                    var text = UiText.VUpdateSuccess;
                    if (remove && file.CanReleaseAfter(profile))
                    {
                        BusyText.Text = UiText.VRemoving;
                        try
                        {
                            var removed = await Task.Run(() => _catalog.RemoveOldAsync([new ModChoice(file, replacement, null)], token), token);
                            text = removed == 1 ? UiText.VUpdateCleaned : UiText.VUpdatePart;
                        }
                        catch (Exception ex)
                        {
                            _log?.LogWarning(ex, "Replacement succeeded but the previous archive could not be removed");
                            text = UiText.VUpdatePart;
                        }
                    }
                    Notify(string.Format(text, next.Info.Version));
                }
                else Notify(UiText.VFileStored);
                _versionFilter = "all";
                VersionSearch.Text = "";
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Failure(ex, ex is InvalidOperationException ? UiText.VChanged : UiText.VFail);
            }
            await ReloadVersionsAsync(token, next?.Id.Value ?? file.Id.Value);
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
