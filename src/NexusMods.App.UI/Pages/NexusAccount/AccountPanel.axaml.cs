using System.Net;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Settings;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk;
using NexusMods.App.UI.Windows;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed partial class AccountPanel : ToolPanel, IDisposable
{
    private LoginManager? _login;
    private UpdateSettings? _settings;
    private IOSInterop? _os;
    private NxmPreferences? _links;
    private int _linkRevision;
    private bool _changingAccount;
    private bool _syncingOptions;
    private CancellationTokenSource? _accountLifetime;
    private Uri? _avatarUrl;
    private Bitmap? _avatar;
    private int _avatarRevision;

    private static string StorageErrorMessage => OperatingSystem.IsWindows()
        ? UiText.AccountStorageError
        : UiText.AccountStorageUnavailable;

    public AccountPanel() => InitializeComponent();

    internal void Resize(double width) => StackColumns(IdentityColumn, UpdateColumn, width);

    internal override void UpdateState(bool idle) => AccountView.IsEnabled = idle;

    internal override void OnAttached()
    {
        var services = Page.Services;
        _login = services.GetRequiredService<LoginManager>();
        _settings = UpdateSettings.For(services);
        _os = services.GetRequiredService<IOSInterop>();
        _links = NxmPreferences.From(services);
        LinksCard.IsVisible = _links != null;
        if (OperatingSystem.IsLinux())
        {
            NxmButton.Content = UiText.NxmUseLinux;
            NxmHelp.Text = UiText.NxmLinuxHelp;
            UndoNxmButton.Content = UiText.NxmRestore;
        }
        RememberAccount.IsEnabled = _login.CanPersist;
        if (OperatingSystem.IsLinux())
            RememberAccount.Content = _login.CanPersist ? UiText.AccountKeyring : UiText.AccountKeyringMissing;
        RememberAccount.IsChecked = RememberAccount.IsEnabled;
        CheckInterval.ItemsSource = new[]
        {
            UiText.AccountChecksOff, UiText.AccountEveryHour, UiText.AccountEverySix,
            UiText.AccountEveryTwelve, UiText.AccountDaily,
        };
    }

    public void Dispose()
    {
        Leave();
        _login = null;
        _settings = null;
        _os = null;
        _links = null;
    }

    internal override void Leave()
    {
        _accountLifetime?.Cancel();
        _accountLifetime?.Dispose();
        _accountLifetime = null;
        _avatarUrl = null;
        ClearEntry();
        _avatarRevision++;
        AccountAvatar.Source = null;
        _avatar?.Dispose();
        _avatar = null;
    }

    internal void ForgetKey()
    {
        PersonalKey.Text = string.Empty;
    }

    private void ClearEntry()
    {
        PersonalKey.Text = string.Empty;
        OAuthExpander.IsExpanded = false;
        _changingAccount = false;
    }

    internal void DisplayAccount()
    {
        if (_login == null) return;
        if (_settings?.ReadFailed == true) Page.Notify(UiText.AccountReadFail, true);
        var info = _login.UserInfo;
        _accountLifetime ??= new CancellationTokenSource();
        SetCheckStatus(Page.Session.Status);
        var connected = info != null;
        var paid = info?.UserRole == UserRole.Premium;
        var plan = info?.UserRole.ToString() ?? UiText.AccountOffline;
        AccountPlan.Text = plan;
        PlanBadge.IsVisible = connected || !_login.Saved;
        PlanBadge.Background = Brush.Parse(paid ? "#493820" : connected ? "#1E403A" : "#352F4B");
        AccountPlan.Foreground = Brush.Parse(paid ? "#FFD18A" : connected ? "#8FE9D2" : "#DACBFF");
        AccountName.Text = info?.Name ?? "Nexus Mods";
        var via = _login.ConnectionKind == NexusLoginKind.Browser ? UiText.AccountViaOAuth : UiText.AccountViaApi;
        AccountMethod.Text = connected || _login.Saved
            ? $"{via}  ·  {(_login.Saved ? UiText.AccountRemembered : UiText.AccountSessionOnly)}"
            : UiText.AccountLimits;
        ToolTip.SetTip(AccountMethod, AccountMethod.Text);
        PlanDescription.Text = _login.StorageError ? StorageErrorMessage
            : connected ? paid ? UiText.AccountPaidInfo : UiText.AccountFreeInfo
            : _login.RestoreStatus switch
            {
                RestoreStatus.Retrying => UiText.AccountRetrying,
                RestoreStatus.Rejected => UiText.AccountInvalid,
                RestoreStatus.Throttled => UiText.AccountThrottled,
                _ => _login.Saved ? UiText.AccountSavedHint : UiText.AccountOfflineHint,
            };
        SignedActions.IsVisible = connected || _login.Saved || _login.StorageError;
        RefreshAccountButton.Content = connected ? UiText.AccountRefresh : UiText.AccountCheckSaved;
        LogoutButton.Content = connected ? UiText.AccountDisconnect : UiText.AccountReset;
        SwitchAccountButton.IsVisible = (connected || _login.Saved) && !_changingAccount;
        AccountEntry.IsVisible = (!connected && !_login.Saved) || _changingAccount;
        OAuthExpander.IsVisible = AccountEntry.IsVisible;
        if (!OAuthId.IsFocused) OAuthId.Text = _login.ClientId ?? string.Empty;
        OAuthCallback.Text = OAuth.OAuthRedirectUrl;
        SignInBrowserButton.IsVisible = SignInBrowserButton.IsEnabled = _login.BrowserReady;
        ConnectKeyButton.Classes.Set("primary", !_login.BrowserReady);
        UpdateLinkStatus();
        SetAvatar(info?.AvatarUrl);
        SyncUpdateSettings();
    }

    private void SetAvatar(Uri? uri)
    {
        if (_avatarUrl == uri) return;
        _avatarUrl = uri;
        var revision = ++_avatarRevision;
        AccountAvatar.Source = null;
        _avatar?.Dispose();
        _avatar = null;
        AccountIcon.IsVisible = true;
        if (uri != null && _accountLifetime is { } lifetime)
            UiOperation.Run(this, () => LoadAvatarAsync(uri, revision, lifetime.Token));
    }

    private async Task LoadAvatarAsync(Uri uri, int revision, CancellationToken token)
    {
        try
        {
            // Avatar requests have no access to the account transport or its credentials.
            using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(12),
                MaxResponseContentBufferSize = 4 * 1024 * 1024,
            };
            using var response = await client.GetAsync(uri, token).ConfigureAwait(true);
            if (!response.IsSuccessStatusCode) return;
            var buffer = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(true);
            var tile = await Task.Run(() => ModArtwork.Thumbnail(buffer, square: true), token).ConfigureAwait(true);
            if (revision != _avatarRevision || token.IsCancellationRequested) return;
            using var image = new MemoryStream(tile, writable: false);
            _avatar = new Bitmap(image);
            AccountAvatar.Source = _avatar;
            AccountIcon.IsVisible = false;
        }
        catch (Exception error) when (SupportDialog.CanReport(error)) { /* The text identity works even when image hosting is down. */ }
    }

    private void AccountKeyChanged(object? sender, TextChangedEventArgs e)
    {
        if (Ready) ConnectKeyButton.IsEnabled = !string.IsNullOrWhiteSpace(PersonalKey.Text);
    }

    private void AccountKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !ConnectKeyButton.IsEnabled) return;
        e.Handled = true;
        ConnectKey(sender, e);
    }

    private void SwitchAccount(object? sender, RoutedEventArgs e)
    {
        ClearEntry();
        _changingAccount = true;
        DisplayAccount();
        PersonalKey.Focus();
    }

    private void VisitApiPage(object? sender, RoutedEventArgs e)
    {
        try { _os?.OpenUri(new Uri("https://www.nexusmods.com/users/myaccount?tab=api")); }
        catch (Exception error) when (SupportDialog.CanReport(error)) { Page.Notify(UiText.AccountFailed, true); }
    }

    private void ConnectKey(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (_login == null || Page.Busy != Operation.None || string.IsNullOrWhiteSpace(PersonalKey.Text)) return;
        var value = PersonalKey.Text;
        var remember = RememberAccount.IsChecked == true;
        PersonalKey.Text = string.Empty;
        await AccountOperation(UiText.AccountConnecting, token => _login.ConnectPersonalAsync(value, remember, token)).ConfigureAwait(true);
    });

    private void RefreshAccount(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (_login != null)
            await AccountOperation(UiText.AccountConnecting, async token =>
                await _login.RefreshAsync(token).ConfigureAwait(true) ?? throw new UnauthorizedAccessException(), rechecking: true).ConfigureAwait(true);
    });

    private void SignInBrowser(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (_login == null || !_login.BrowserReady) return;
        if (!string.Equals(OAuthId.Text?.Trim(), _login.ClientId, StringComparison.Ordinal)) { Page.Notify(UiText.AccountOAuthWrong, true); return; }
        var remember = RememberAccount.IsChecked == true;
        PersonalKey.Text = string.Empty;
        await AccountOperation(UiText.AccountOAuthWait, token => _login.ConnectBrowserAsync(remember, token), browser: true).ConfigureAwait(true);
    });

    private void DisconnectAccount(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (_login == null || Page.Busy != Operation.None) return;
        await Page.RunAsync(Operation.Account, UiText.AccountConnecting, async _ =>
        {
            try
            {
                ClearEntry();
                Page.Session.StopCheck();
                await _login.Logout().ConfigureAwait(true);
                Page.Notify(UiText.AccountDisconnected);
            }
            catch (Exception error) when (SupportDialog.CanReport(error)) { Page.Notify(StorageErrorMessage, true); }
            finally { DisplayAccount(); }
        }).ConfigureAwait(true);
    });

    private Task AccountOperation(string label, Func<CancellationToken, Task<UserInfo>> action,
        bool browser = false, bool rechecking = false) =>
        Page.RunAsync(Operation.Account, label, async token =>
        {
            try
            {
                var result = await action(token).ConfigureAwait(true);
                ClearEntry();
                Page.Notify(UiMessage.Format(UiText.AccountSigned, result.Name, result.UserRole));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) when (SupportDialog.CanReport(ex))
            {
                // The account card already explains the failed check and how to recover.
                if (rechecking && _login is { UserInfo: null, RestoreStatus: not RestoreStatus.None }) return;
                // Do not serialize HTTP requests or error details into UI diagnostics.
                Page.Notify(ex switch
                {
                    OperationCanceledException when browser => UiText.ROAuthDenied,
                    TimeoutException when browser => UiText.ROAuthTimed,
                    ArgumentException when !browser => UiText.AccountBadFormat,
                    UnauthorizedAccessException when _login?.StorageError == true => StorageErrorMessage,
                    UnauthorizedAccessException => UiText.AccountInvalid,
                    OperationCanceledException => UiText.Cancelled,
                    CryptographicException or IOException or PlatformNotSupportedException => StorageErrorMessage,
                    HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => UiText.AccountThrottled,
                    _ => browser ? UiText.ROAuthFailed : UiText.AccountFailed,
                }, true);
            }
            finally { DisplayAccount(); }
        });

    private void OpenRegistrationHelp(object? sender, RoutedEventArgs e)
    {
        try { _os?.OpenUri(new Uri("https://help.nexusmods.com/article/114-api-acceptable-use-policy")); }
        catch (Exception error) when (SupportDialog.CanReport(error)) { Page.Notify(UiText.ROAuthGuide); }
    }

    private void SaveBrowserClient(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_login == null) return;
            _login.ConfigureBrowser(OAuthId.Text);
            OAuthId.Text = _login.ClientId ?? "";
            DisplayAccount();
            if (_login.BrowserReady)
            {
                OAuthExpander.IsExpanded = false;
                AccountView.Offset = default;
                SignInBrowserButton.Focus();
            }
            Page.Notify(_login.BrowserReady ? UiText.ROAuthReady : UiText.AccountOAuthHelp);
        }
        catch (Exception error) when (SupportDialog.CanReport(error)) { Page.Notify(UiText.AccountOAuthWrong, true); }
    }

    internal void FocusLinkSettings()
    {
        if (!LinksCard.IsVisible) return;
        Dispatcher.UIThread.Post(() =>
        {
            LinksCard.BringIntoView();
            NxmButton.Focus();
        }, DispatcherPriority.Loaded);
    }

    internal void UpdateLinkStatus()
    {
        if (_links is not { } links || _accountLifetime is null) return;
        var token = _accountLifetime.Token;
        var revision = ++_linkRevision;
        UiOperation.Run(this, async () =>
        {
            try
            {
                var status = await links.ReadAsync(token).ConfigureAwait(true);
                if (token.IsCancellationRequested || revision != _linkRevision) return;
                OAuthNxmHint.IsVisible = _login?.BrowserReady == true && !status.IsDefault;
                NxmIndicator.Text = status.IsDefault ? UiText.AccountNxmReady : UiText.AccountNxmUnknown;
                NxmButton.IsVisible = !status.IsDefault || OperatingSystem.IsWindows();
                UndoNxmButton.IsVisible = links.CanUndo(status);
            }
            catch (Exception error) when (SupportDialog.CanReport(error))
            {
                if (token.IsCancellationRequested || revision != _linkRevision) return;
                UndoNxmButton.IsVisible = false;
                NxmButton.IsVisible = true;
                NxmIndicator.Text = UiText.NxmStatusUnavailable;
            }
        });
    }

    private void ConfigureNxm(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (_links is not { } links || _accountLifetime is null || !LinkActions.IsEnabled) return;
        var token = _accountLifetime.Token;
        var undo = ReferenceEquals(sender, UndoNxmButton);
        LinkActions.IsEnabled = false;
        try
        {
            await links.ChangeAsync(undo, token).ConfigureAwait(true);
            if (token.IsCancellationRequested) return;
            if (undo) Page.Notify(OperatingSystem.IsWindows() ? UiText.NxmRemoved : UiText.NxmRestored);
            else if (OperatingSystem.IsWindows())
                Page.Notify(UiText.AccountNxmAfter + (NmaPaths.IsPortable ? " " + UiText.AccountNxmPortable : ""));
        }
        catch (Exception error) when (SupportDialog.CanReport(error))
        {
            if (!token.IsCancellationRequested) Page.Notify(UiText.NxmChangeFailed, true);
        }
        finally
        {
            LinkActions.IsEnabled = true;
            if (!token.IsCancellationRequested) UpdateLinkStatus();
        }
    });
}
