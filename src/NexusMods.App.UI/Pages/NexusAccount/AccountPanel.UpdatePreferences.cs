using Avalonia.Interactivity;
using NexusMods.Features.Updates;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed partial class AccountPanel
{
    internal void SetCheckStatus(string status)
    {
        LastVersionCheck.Text = status;
    }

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
        if (!Ready || _syncingOptions || _settings == null || CheckInterval.SelectedIndex < 0) return;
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
            if (next.CheckHours == 0) Page.Session.StopCheck();
            else if (previousHours != next.CheckHours) Page.Session.RequestCheck();
            if (Page.NoticePanel.IsVisible) Page.NoticePanel.IsVisible = false;
        }
        catch (Exception)
        {
            SyncUpdateSettings();
            Page.Notify(UiText.AccountSaveFail, true);
        }
    }
}
