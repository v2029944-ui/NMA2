using System.Net;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI.Workbench;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk;

namespace NexusMods.App.UI.Pages.ModTools;

public partial class ModToolsView
{
    private LoginManager? _login;
    private UpdateSettings? _settings;
    private IOSInterop? _os;
    private bool _changingAccount;
    private bool _syncingOptions;
    private CancellationTokenSource? _accountLifetime;
    private Uri? _avatarUrl;
    private Bitmap? _avatar;
    private int _avatarRevision;

    internal void AccountChanged()
    {
        if (_tab == ModTool.Account) DisplayAccount();
        if (CanRefreshVersionList) _ = ReadVersionsAsync();
    }

    private void AttachAccount(IServiceProvider services)
    {
        _login = services.GetRequiredService<LoginManager>();
        _settings = UpdateSettings.For(services);
        _os = services.GetRequiredService<IOSInterop>();
        RememberAccount.IsEnabled = OperatingSystem.IsWindows();
        RememberAccount.IsChecked = RememberAccount.IsEnabled;
        CheckInterval.ItemsSource = new[]
        {
            UiText.AccountChecksOff, UiText.AccountEveryHour, UiText.AccountEverySix,
            UiText.AccountEveryTwelve, UiText.AccountDaily,
        };
    }

    private void DetachAccount()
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
        if (_tab == ModTool.Account) PersonalKey.Text = string.Empty;
    }

    private void ClearEntry()
    {
        PersonalKey.Text = string.Empty;
        OAuthExpander.IsExpanded = false;
        _changingAccount = false;
    }

    private void DisplayAccount()
    {
        if (_login == null) return;
        var info = _login.UserInfo;
        _accountLifetime ??= new CancellationTokenSource();
        SetCheckStatus(_session.Status);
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
        PlanDescription.Text = _login.StorageError ? UiText.AccountStorageError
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
        var ownsNxm = OwnsNxm();
        OAuthNxmHint.IsVisible = _login.BrowserReady && !ownsNxm && OperatingSystem.IsWindows();
        NxmButton.IsEnabled = OperatingSystem.IsWindows();
        NxmIndicator.Text = ownsNxm ? UiText.AccountNxmReady : UiText.AccountNxmUnknown;
        if (_avatarUrl != info?.AvatarUrl)
        {
            _avatarUrl = info?.AvatarUrl;
            _avatarRevision++;
            AccountAvatar.Source = null;
            _avatar?.Dispose();
            _avatar = null;
            AccountIcon.IsVisible = true;
            if (_avatarUrl != null && _accountLifetime != null)
                _ = LoadAvatarAsync(_avatarUrl, _avatarRevision, _accountLifetime.Token);
        }
        SyncUpdateSettings();
    }

    private async Task LoadAvatarAsync(Uri uri, int revision, CancellationToken token)
    {
        try
        {
            // Avatar requests have no access to the account transport or its credentials.
            using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 4 * 1024 * 1024,
            };
            using var response = await client.GetAsync(uri, token);
            if (!response.IsSuccessStatusCode) return;
            var buffer = await response.Content.ReadAsByteArrayAsync(token);
            var tile = await Task.Run(() => ModArtwork.Thumbnail(buffer, square: true), token);
            if (revision != _avatarRevision || token.IsCancellationRequested) return;
            _avatar = new Bitmap(new MemoryStream(tile, writable: false));
            AccountAvatar.Source = _avatar;
            AccountIcon.IsVisible = false;
        }
        catch (Exception) { /* The text identity works even when image hosting is down. */ }
    }

    private void AccountKeyChanged(object? sender, TextChangedEventArgs e)
    {
        if (_loaded) ConnectKeyButton.IsEnabled = !string.IsNullOrWhiteSpace(PersonalKey.Text);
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
        catch (Exception) { Notify(UiText.AccountFailed, true); }
    }

    private async void ConnectKey(object? sender, RoutedEventArgs e)
    {
        if (_login == null || _busy != Operation.None || string.IsNullOrWhiteSpace(PersonalKey.Text)) return;
        var value = PersonalKey.Text;
        var remember = RememberAccount.IsChecked == true;
        PersonalKey.Text = string.Empty;
        await AccountOperation(UiText.AccountConnecting, token => _login.ConnectPersonalAsync(value, remember, token));
    }

    private async void RefreshAccount(object? sender, RoutedEventArgs e)
    {
        if (_login != null)
            await AccountOperation(UiText.AccountConnecting, async token =>
                await _login.RefreshAsync(token) ?? throw new UnauthorizedAccessException(), rechecking: true);
    }

    private async void SignInBrowser(object? sender, RoutedEventArgs e)
    {
        if (_login == null || !_login.BrowserReady) return;
        if (OAuthId.Text?.Trim() != _login.ClientId) { Notify(UiText.AccountOAuthWrong, true); return; }
        var remember = RememberAccount.IsChecked == true;
        PersonalKey.Text = string.Empty;
        await AccountOperation(UiText.AccountOAuthWait, token => _login.ConnectBrowserAsync(remember, token), browser: true);
    }

    private async void DisconnectAccount(object? sender, RoutedEventArgs e)
    {
        if (_login == null || _busy != Operation.None) return;
        await Run(Operation.Account, UiText.AccountConnecting, async _ =>
        {
            try
            {
                ClearEntry();
                _session.StopCheck();
                await _login.Logout();
                Notify(UiText.AccountDisconnected);
            }
            catch (Exception) { Notify(UiText.AccountStorageError, true); }
            finally { DisplayAccount(); }
        });
    }

    private Task AccountOperation(string label, Func<CancellationToken, Task<UserInfo>> action,
        bool browser = false, bool rechecking = false) =>
        Run(Operation.Account, label, async token =>
        {
            try
            {
                var result = await action(token);
                ClearEntry();
                Notify(string.Format(UiText.AccountSigned, result.Name, result.UserRole));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                // The account card already explains the failed check and how to recover.
                if (rechecking && _login is { UserInfo: null, RestoreStatus: not RestoreStatus.None }) return;
                // Do not serialize HTTP requests or error details into UI diagnostics.
                Notify(ex switch
                {
                    OperationCanceledException when browser => UiText.ROAuthDenied,
                    TimeoutException when browser => UiText.ROAuthTimed,
                    ArgumentException when !browser => UiText.AccountBadFormat,
                    UnauthorizedAccessException when _login?.StorageError == true => UiText.AccountStorageError,
                    UnauthorizedAccessException => UiText.AccountInvalid,
                    OperationCanceledException => UiText.Cancelled,
                    CryptographicException or IOException or PlatformNotSupportedException => UiText.AccountStorageError,
                    HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => UiText.AccountThrottled,
                    _ => browser ? UiText.ROAuthFailed : UiText.AccountFailed,
                }, true);
            }
            finally { DisplayAccount(); }
        });

    private void OpenRegistrationHelp(object? sender, RoutedEventArgs e)
    {
        try { _os?.OpenUri(new Uri("https://help.nexusmods.com/article/114-api-acceptable-use-policy")); }
        catch (Exception) { Notify(UiText.ROAuthGuide); }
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
            Notify(_login.BrowserReady ? UiText.ROAuthReady : UiText.AccountOAuthHelp);
        }
        catch (Exception) { Notify(UiText.AccountOAuthWrong, true); }
    }

    private static bool OwnsNxm()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var choice = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\nxm\UserChoice");
            var id = choice?.GetValue("ProgId") as string ?? "nxm";
            if (!id.Equals("NMA2.nxm", StringComparison.OrdinalIgnoreCase) &&
                !id.Equals("nxm", StringComparison.OrdinalIgnoreCase)) return false;
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{id}\shell\open\command");
            return key?.GetValue(null) is string command &&
                   command.StartsWith($"\"{Environment.ProcessPath}\" ", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    private async void ConfigureNxm(object? sender, RoutedEventArgs e)
    {
        if (_os == null || !OperatingSystem.IsWindows()) return;
        try
        {
            await _os.RegisterUriSchemeHandler("nxm", setAsDefaultHandler: false);
            Notify(UiText.AccountNxmAfter + (NmaPaths.IsPortable ? " " + UiText.AccountNxmPortable : ""));
        }
        catch (Exception) { Notify(UiText.AccountNxmError, true); }
    }
}
