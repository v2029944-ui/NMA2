using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.App.UI.Controls.Navigation;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.Overlays;
using NexusMods.App.UI.Overlays.Updater;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.Networking.ModUpdates;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using R3;

namespace NexusMods.App.UI.Pages.ModTools;

internal sealed partial class ModToolsSession : IDisposable
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduled update check failed")]
    private static partial void LogCheckFailure(ILogger logger, Exception error);

    private readonly MainWindowViewModel _owner;
    private readonly IUpdateCatalog _catalog;
    private readonly UpdateSettings _settings;
    private readonly LoginManager _login;
    private readonly ILogger<ModToolsSession> _log;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IDisposable _accountSubscription;
    private readonly HashSet<ModToolsView> _views = [];
    private readonly HashSet<CancellationTokenSource> _imports = [];

    internal LoadoutId? HomeProfile { get; set; }
    internal (string[] Files, ReviewReport? Report, int Selection) ArchiveQueue { get; set; } = ([], null, -1);
    private (ModToolContext Page, Action<ModToolsView> Run)? _request;
    private string _status = UiText.AccountCheckNo;
    private DispatcherTimer? _checkTimer;
    private DateTimeOffset? _lastCheck;
    private DateTimeOffset? _retryAfter;
    private ulong? _checkAccount;
    private bool _purging;
    private DateTimeOffset _nextPurge;
    private CancellationTokenSource? _scheduledCall;
    private Action? _retryClose;

    public ModToolsSession(MainWindowViewModel owner)
    {
        _owner = owner;
        owner.ToolSession = this;
        _catalog = owner.Services.GetRequiredService<IUpdateCatalog>();
        _settings = UpdateSettings.For(owner.Services);
        _login = owner.Services.GetRequiredService<LoginManager>();
        _log = owner.Services.GetRequiredService<ILogger<ModToolsSession>>();
        _accountSubscription = _login.UserInfoObservable.Subscribe(_ =>
            Dispatcher.UIThread.Post(OnAccountChanged));
        _checkAccount = _login.UserInfo?.UserId.Value;
        Schedule(() => RestoreAccountAsync(_lifetime.Token));
        StartScheduledChecks();
    }

    private async Task RestoreAccountAsync(CancellationToken token)
    {
        try { await _login.GetUserInfoAsync(token); }
        catch (OperationCanceledException) { return; }
        if (!token.IsCancellationRequested) OnAccountChanged();
    }

    private void OnAccountChanged()
    {
        if (_lifetime.IsCancellationRequested) return;
        SetCheckAccount(_login.UserInfo?.UserId.Value);
        foreach (var page in ActiveViews())
        {
            page.Account?.DisplayAccount();
            page.Versions?.AccountChanged();
        }
        RequestCheck();
    }

    private IEnumerable<ModToolsView> ActiveViews() => _views.Where(view => view.Parent != null).ToArray();

    internal void PageChanged(ModToolPageViewModel? active)
    {
        foreach (var page in _views)
            if (!ReferenceEquals(active?.Content, page)) page.Account?.ForgetKey();
    }

    private bool IsBusy => _imports.Count > 0 || _views.Any(view => !view.CanLeave);
    internal void BeginImport(CancellationTokenSource operation) => _imports.Add(operation);

    internal void EndImport(CancellationTokenSource operation)
    {
        _imports.Remove(operation);
        RetryCloseWhenIdle();
    }
    internal string Status
    {
        get => _status;
        private set
        {
            _status = value;
            foreach (var view in ActiveViews()) view.Account?.SetCheckStatus(value);
        }
    }

    internal ModToolsView Acquire(ModToolPageViewModel page)
    {
        var view = page.Content ?? new ModToolsView();
        view.Connect(_owner, this);
        _views.Add(view);
        return view;
    }

    internal void Release(ModToolsView page)
    {
        // A hidden tab can still be finishing a write or unwinding a database read.
        if (page.CanRelease) _views.Remove(page);
    }

    internal void Open(ModTool tool, LoadoutId? profile = null, Action<ModToolsView>? request = null)
    {
        var controller = _owner.WorkspaceController;
        var context = new ModToolContext { Tool = tool, Profile = profile };
        var page = context.Page();
        Navigate(context, () =>
        {
            var workspace = profile is { } id
                ? controller.ChangeOrCreateWorkspaceByContext(
                    (LoadoutContext loadout) => loadout.LoadoutId == id,
                    () => page, () => new LoadoutContext { LoadoutId = id })
                : tool is ModTool.About or ModTool.Account
                    ? controller.ActiveWorkspace
                    : controller.ChangeOrCreateWorkspaceByContext<HomeContext>(() => page);
            controller.OpenPage(workspace.Id, page, controller.GetDefaultOpenPageBehavior(page, NavigationInput.Default));
            return workspace.SelectedTab?.Contents.ViewModel as ModToolPageViewModel;
        }, request);
    }

    // A request from a library row belongs to this navigation only. Never persist
    // a review, an update or a cleanup action in the workspace history.
    private void Navigate(ModToolContext target, Func<ModToolPageViewModel?> open, Action<ModToolsView>? request)
    {
        if (request != null) _request = (target, request);
        try
        {
            var page = open();
            if (page?.Context != target || TakeRequest(target) is not { } run) return;
            if (page.Content is { Parent: not null } view) run(view);
            else page.Pending = run;
        }
        finally { _request = null; }
    }

    internal Action<ModToolsView>? TakeRequest(ModToolContext target)
    {
        if (_request is not { } value || value.Page != target) return null;
        _request = null;
        return value.Run;
    }

    internal void StopCheck() => _scheduledCall?.Cancel();

    internal bool DeferCloseIfBusy(Action retryClose)
    {
        if (_retryClose != null || _views.Any(view => view.DeferCloseIfBusy())) return true;
        if (!_purging && _scheduledCall == null && _imports.Count == 0) return false;
        _retryClose = retryClose;
        foreach (var import in _imports.ToArray()) import.Cancel();
        StopCheck();
        return true;
    }

    private void RetryCloseWhenIdle()
    {
        if (_retryClose is not { } close || _imports.Count > 0 || _purging || _scheduledCall != null) return;
        Dispatcher.UIThread.Post(() =>
        {
            _retryClose = null;
            if (!_lifetime.IsCancellationRequested) close();
        });
    }

    internal void CancelOperations()
    {
        foreach (var import in _imports.ToArray()) import.Cancel();
        foreach (var page in _views) page.RequestCancellation();
    }

    public void Dispose()
    {
        if (ReferenceEquals(_owner.ToolSession, this)) _owner.ToolSession = null;
        StopScheduledChecks();
        _accountSubscription.Dispose();
        foreach (var import in _imports.ToArray()) import.Cancel();
        _lifetime.Cancel();
        _lifetime.Dispose();
        foreach (var page in _views.ToArray()) page.Leave(closing: true);
        _views.Clear();
    }

    private void StartScheduledChecks()
    {
        if (_checkTimer != null) return;
        _checkTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _checkTimer.Tick += ScheduledCheck;
        _checkTimer.Start();
        Schedule(RunScheduledTasksAsync);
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
        if (_purging || IsBusy || _scheduledCall != null || _retryClose != null ||
            _lifetime.IsCancellationRequested || now < _nextPurge) return;
        var token = _lifetime.Token;
        _purging = true;
        try
        {
            var removed = await Task.Run(() => _catalog.PurgeExpiredAsync(now, token), token);
            _nextPurge = now.AddHours(1);
            if (removed > 0 && !token.IsCancellationRequested)
                foreach (var page in ActiveViews()) page.Versions?.ArchivesExpired();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _log?.LogWarning("Archive cleanup deferred ({Type})", ex.GetType().Name);
            _nextPurge = now.AddMinutes(5);
        }
        finally
        {
            _purging = false;
            RetryCloseWhenIdle();
        }
    }

    private void SetCheckAccount(ulong? account)
    {
        if (_checkAccount == account) return;
        _scheduledCall?.Cancel();
        _checkAccount = account;
        _lastCheck = null;
        _retryAfter = null;
        Status = UiText.AccountCheckNo;
    }

    internal void RequestCheck() => Schedule(CheckIfDueAsync);

    private void ScheduledCheck(object? sender, EventArgs e) => Schedule(RunScheduledTasksAsync);

    private void Schedule(Func<Task> work) =>
        _ = UiOperation.ObserveAsync(work, nameof(ModToolsSession), _ =>
        {
            if (!_lifetime.IsCancellationRequested) DeferCheck(15);
            return Task.CompletedTask;
        });

    private async Task RunScheduledTasksAsync()
    {
        if (!_lifetime.IsCancellationRequested && !IsBusy && _login.AccountCheckDue)
            await RestoreAccountAsync(_lifetime.Token);
        await PurgeArchivesAsync();
        await CheckIfDueAsync().ConfigureAwait(true);
        await CheckManagerAsync().ConfigureAwait(true);
    }

    internal async Task CheckManagerAsync()
    {
        if (_lifetime.IsCancellationRequested || IsBusy) return;
        var token = _lifetime.Token;
        var overlay = await UpdaterViewModel.CreateIfNeeded(_owner.Services, token).ConfigureAwait(true);
        if (token.IsCancellationRequested || overlay is null) return;
        _owner.Services.GetRequiredService<IOverlayController>().Enqueue(overlay);
    }

    internal async Task CheckIfDueAsync()
    {
        if (_retryClose != null || _lifetime.IsCancellationRequested) return;
        var now = DateTimeOffset.UtcNow;
        SetCheckAccount(_login.UserInfo?.UserId.Value);
        if (_scheduledCall != null || _purging || _login.RestoreStatus == RestoreStatus.Throttled ||
            _views.Any(page => page.IsMutating || page.ChangingAccount) ||
            _checkAccount is not { } account || _login.UserInfo?.UserId.Value != account ||
            now < _retryAfter || !_settings.Current.IsDue(now, _lastCheck)) return;

        using var call = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _scheduledCall = call;
        call.CancelAfter(TimeSpan.FromMinutes(3));
        Status = UiText.VChecking;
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
            Status = string.Format(UiText.AccountCheckDone, DateTime.Now.ToString("HH:mm"), count);
            if (result.Missing > 0) Status += " " + string.Format(UiText.VPagesSkipped, result.Missing);
            foreach (var page in ActiveViews())
                if (page.Versions is { } versions) await versions.UpdateVersionListAsync(call.Token).ConfigureAwait(true);
        }
        catch (Exception e) when (SupportDialog.CanReport(e))
        {
            if (e is not OperationCanceledException) LogCheckFailure(_log, e);
            // A timeout can be retried. A sign-out, disabled schedule or closed window must stay idle.
            if (_retryClose == null && _lifetime is { IsCancellationRequested: false } && _settings.Current.CheckHours > 0 &&
                _checkAccount == account && _login.UserInfo?.UserId.Value == account)
                DeferCheck(15);
        }
        finally
        {
            _scheduledCall = null;
            RetryCloseWhenIdle();
        }
    }

    private void DeferCheck(int minutes)
    {
        _retryAfter = DateTimeOffset.UtcNow.AddMinutes(minutes);
        Status = UiText.AccountCheckError;
    }
}
