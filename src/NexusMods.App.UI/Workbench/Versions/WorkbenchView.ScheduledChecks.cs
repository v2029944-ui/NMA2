using Avalonia.Interactivity;
using Avalonia.Threading;
using NexusMods.Networking.ModUpdates;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

public partial class WorkbenchView
{
    private DispatcherTimer? _checkTimer;
    private DateTimeOffset? _lastCheck;
    private bool _checkingSchedule;
    private CancellationTokenSource? _scheduledCall;

    private void SyncUpdateSettings()
    {
        if (_settings == null) return;
        var value = _settings.Current;
        _syncingOptions = true;
        try
        {
            AutoRemoveSwitch.IsChecked = value.RemoveOld;
            SnapshotSwitch.IsChecked = value.Snapshot;
            CheckInterval.SelectedIndex = Array.IndexOf(UpdatePreferences.Intervals, value.CheckHours);
            LastVersionCheck.IsVisible = value.CheckHours > 0;
            if (_lastCheck == null) LastVersionCheck.Text = UiText.AccountCheckNo;
        }
        finally { _syncingOptions = false; }
    }

    private void UpdatePreferenceChanged(object? sender, RoutedEventArgs e)
    {
        if (!_loaded || _syncingOptions || _settings == null || CheckInterval.SelectedIndex < 0) return;
        var next = new UpdatePreferences(AutoRemoveSwitch.IsChecked == true, SnapshotSwitch.IsChecked == true,
            UpdatePreferences.Intervals[CheckInterval.SelectedIndex]);
        try
        {
            _settings.Write(next);
            LastVersionCheck.IsVisible = next.CheckHours > 0;
            if (next.CheckHours == 0) _scheduledCall?.Cancel();
            if (NoticePanel.IsVisible) NoticePanel.IsVisible = false;
        }
        catch (Exception)
        {
            SyncUpdateSettings();
            Notify(UiText.AccountSaveFail, true);
        }
    }

    private void StartScheduledChecks()
    {
        if (_checkTimer != null) return;
        _checkTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _checkTimer.Tick += ScheduledCheck;
        _checkTimer.Start();
    }

    private void StopScheduledChecks()
    {
        if (_checkTimer != null)
        {
            _checkTimer.Stop();
            _checkTimer.Tick -= ScheduledCheck;
            _checkTimer = null;
        }
        _scheduledCall?.Cancel();
    }

    private async void ScheduledCheck(object? sender, EventArgs e)
    {
        if (_busy != Operation.None || _catalog == null || _checkingSchedule || !_catalog.SignedIn ||
            _settings == null || ConfirmPanel.IsVisible || _accountLifetime == null ||
            !_settings.Current.IsDue(DateTimeOffset.UtcNow, _lastCheck)) return;
        _checkingSchedule = true;
        _lastCheck = DateTimeOffset.UtcNow;
        using var call = CancellationTokenSource.CreateLinkedTokenSource(_accountLifetime.Token);
        _scheduledCall = call;
        call.CancelAfter(TimeSpan.FromMinutes(3));
        var identity = _login?.UserInfo;
        try
        {
            var result = await Task.Run(() => _catalog.CheckOnlineAsync(null, call.Token), call.Token);
            if (identity != _login?.UserInfo || call.IsCancellationRequested) return;
            if (result.Status != CacheUpdaterResultStatus.Ok)
            {
                LastVersionCheck.Text = UiText.AccountCheckError;
                return;
            }
            var entries = await Task.Run(() => _catalog.ReadAsync(null, call.Token), call.Token);
            if (identity != _login?.UserInfo || call.IsCancellationRequested) return;
            var count = entries.Where(c => c.HasUpdate).DistinctBy(c => c.Target).Count();
            LastVersionCheck.Text = string.Format(UiText.AccountCheckDone, DateTime.Now.ToString("HH:mm"), count);
            if (result.Missing > 0) LastVersionCheck.Text += " " + string.Format(UiText.VPagesSkipped, result.Missing);
            if (count > 0) NetworkState.Text = string.Format(UiText.VChecked, count);
            if (IsVisible && _tab == Tab.Versions && _busy == Operation.None && !ConfirmPanel.IsVisible)
                await ReadVersionsAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { LastVersionCheck.Text = UiText.AccountCheckError; }
        finally
        {
            _scheduledCall = null;
            _checkingSchedule = false;
        }
    }
}
