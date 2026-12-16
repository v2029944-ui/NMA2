using Avalonia.Interactivity;
using NexusMods.App.UI.Workbench;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public partial class ModToolsView
{
    internal void SetCheckStatus(string status)
    {
        if (_tab == ModTool.Account) LastVersionCheck.Text = status;
    }

    internal void ArchivesExpired()
    {
        if (CanLeave && _tool == VersionTool.History) ShowActivity();
    }

    internal Task UpdateVersionListAsync(CancellationToken token) =>
        CanRefreshVersionList ? ReloadVersionsAsync(token, background: true) : Task.CompletedTask;

    private void SyncUpdateSettings()
    {
        if (_settings == null) return;
        var value = _settings.Current;
        _syncingOptions = true;
        try
        {
            AutoRemoveSwitch.IsChecked = value.RemoveOld;
            SnapshotSwitch.IsChecked = value.Snapshot;
            RollbackSwitch.IsChecked = value.KeepRollback;
            RollbackSwitch.IsEnabled = value.RemoveOld && !value.Snapshot;
            RepeatOptionsSwitch.IsChecked = !value.AskForComponents;
            CheckInterval.SelectedIndex = Array.IndexOf(UpdatePreferences.Intervals, value.CheckHours);
            LastVersionCheck.IsVisible = value.CheckHours > 0 && _login?.UserInfo != null;
        }
        finally { _syncingOptions = false; }
    }

    private void UpdatePreferenceChanged(object? sender, RoutedEventArgs e)
    {
        if (!_loaded || _syncingOptions || _settings == null || CheckInterval.SelectedIndex < 0) return;
        var next = new UpdatePreferences(AutoRemoveSwitch.IsChecked == true, SnapshotSwitch.IsChecked == true,
            UpdatePreferences.Intervals[CheckInterval.SelectedIndex])
        {
            KeepRollback = RollbackSwitch.IsChecked == true,
            AskForComponents = RepeatOptionsSwitch.IsChecked != true,
        };
        try
        {
            var previousHours = _settings.Current.CheckHours;
            _settings.Write(next);
            RollbackSwitch.IsEnabled = next.RemoveOld && !next.Snapshot;
            LastVersionCheck.IsVisible = next.CheckHours > 0 && _login?.UserInfo != null;
            if (next.CheckHours == 0) _session.StopCheck();
            else if (previousHours != next.CheckHours) _ = _session.CheckIfDueAsync();
            if (NoticePanel.IsVisible) NoticePanel.IsVisible = false;
        }
        catch (Exception)
        {
            SyncUpdateSettings();
            Notify(UiText.AccountSaveFail, true);
        }
    }
}
