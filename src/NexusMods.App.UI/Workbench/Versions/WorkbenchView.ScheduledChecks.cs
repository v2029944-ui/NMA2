using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using NexusMods.Networking.ModUpdates;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

public partial class WorkbenchView
{
    private DispatcherTimer? _checkTimer;
    private DateTimeOffset? _lastCheck;
    private DateTimeOffset? _retryAfter;
    private ulong? _checkAccount;
    private bool _purging;
    private DateTimeOffset _nextPurge;
    private CancellationTokenSource? _scheduledCall;
    private Action? _retryClose;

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
            LastVersionCheck.IsVisible = value.CheckHours > 0 && _checkAccount.HasValue;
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
            LastVersionCheck.IsVisible = next.CheckHours > 0 && _checkAccount.HasValue;
            if (next.CheckHours == 0) _scheduledCall?.Cancel();
            else if (previousHours != next.CheckHours) _ = CheckIfDueAsync();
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
        _ = RunScheduledTasksAsync();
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

    private async Task PurgeArchivesAsync()
    {
        var now = DateTimeOffset.UtcNow;
        if (_purging || _busy != Operation.None || _scheduledCall != null || _catalog == null ||
            _accountLifetime == null || DialogOpen || now < _nextPurge) return;
        var token = _accountLifetime.Token;
        _purging = true;
        try
        {
            var removed = await Task.Run(() => _catalog.PurgeExpiredAsync(now, token), token);
            _nextPurge = now.AddHours(1);
            if (removed > 0 && !token.IsCancellationRequested && _busy == Operation.None &&
                !DialogOpen && _tool == VersionTool.History) ShowActivity();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log?.LogWarning("Archive cleanup deferred ({Type})", ex.GetType().Name);
            _nextPurge = now.AddMinutes(5);
        }
        finally { _purging = false; }
    }

    private void SetCheckAccount(ulong? account)
    {
        if (_checkAccount == account) return;
        _scheduledCall?.Cancel();
        _checkAccount = account;
        _lastCheck = null;
        _retryAfter = null;
        LastVersionCheck.Text = UiText.AccountCheckNo;
    }

    private async void ScheduledCheck(object? sender, EventArgs e) => await RunScheduledTasksAsync();

    private async Task RunScheduledTasksAsync()
    {
        await PurgeArchivesAsync();
        await CheckIfDueAsync();
    }

    private async Task CheckIfDueAsync()
    {
        var now = DateTimeOffset.UtcNow;
        if (_scheduledCall != null || _purging || _busy != Operation.None || DialogOpen ||
            _accountLifetime == null || _catalog == null || _settings == null ||
            _checkAccount is not { } account || _login?.UserInfo?.UserId.Value != account ||
            now < _retryAfter || !_settings.Current.IsDue(now, _lastCheck)) return;

        using var call = CancellationTokenSource.CreateLinkedTokenSource(_accountLifetime.Token);
        _scheduledCall = call;
        call.CancelAfter(TimeSpan.FromMinutes(3));
        LastVersionCheck.Text = UiText.VChecking;
        try
        {
            var result = await Task.Run(() => _catalog.CheckOnlineAsync(null, call.Token), call.Token);
            call.Token.ThrowIfCancellationRequested();
            if (_login.UserInfo?.UserId.Value != account) return;
            if (result.Status != CacheUpdaterResultStatus.Ok)
            {
                DeferCheck(result.Status == CacheUpdaterResultStatus.Throttled ? 1 : 15);
                return;
            }

            var entries = await Task.Run(() => _catalog.ReadAsync(null, call.Token), call.Token);
            call.Token.ThrowIfCancellationRequested();
            if (_login.UserInfo?.UserId.Value != account) return;
            _lastCheck = DateTimeOffset.UtcNow;
            _retryAfter = null;
            var count = entries.Where(c => c.HasUpdate).DistinctBy(c => c.Target).Count();
            LastVersionCheck.Text = string.Format(UiText.AccountCheckDone, DateTime.Now.ToString("HH:mm"), count);
            if (result.Missing > 0) LastVersionCheck.Text += " " + string.Format(UiText.VPagesSkipped, result.Missing);
            NetworkState.Text = count > 0 ? string.Format(UiText.VChecked, count) : UiText.AccountOnline;
            if (CanRefreshVersionList)
                await ReloadVersionsAsync(call.Token, background: true);
        }
        catch (Exception)
        {
            // A timeout can be retried. A sign-out, disabled schedule or closed window must stay idle.
            if (_retryClose == null && _accountLifetime is { IsCancellationRequested: false } && _settings.Current.CheckHours > 0 &&
                _checkAccount == account && _login.UserInfo?.UserId.Value == account)
                DeferCheck(15);
        }
        finally
        {
            _scheduledCall = null;
            if (_retryClose is { } close)
            {
                _retryClose = null;
                Dispatcher.UIThread.Post(close);
            }
        }
    }

    private void DeferCheck(int minutes)
    {
        _retryAfter = DateTimeOffset.UtcNow.AddMinutes(minutes);
        LastVersionCheck.Text = UiText.AccountCheckError;
    }
}
