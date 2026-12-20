using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Overlays.Updater;
using NexusMods.App.UI.Settings;
using NexusMods.Features.Updates;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Settings;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed partial class AboutPanel : ToolPanel
{
    private ISettingsManager? _settings;
    private Version? _available;
    private CancellationTokenSource? _verification;
    private bool _syncing;

    public AboutPanel() => InitializeComponent();

    internal override void OnAttached()
    {
        _settings = Page.Services.GetRequiredService<ISettingsManager>();
        var version = ApplicationConstants.Version;
        BuildTitle.Text = $"NMA2  ·  {version.ToString(version.Build >= 0 ? 3 : 2)}";
        CheckApplication.IsVisible = CheckDescription.IsVisible = UpdateChecker.ShouldCheckForUpdate();
        PublisherInfo.Text = ReleaseVerifier.Configured ? UiText.ManagerVerifyInfo : UiText.ManagerNoPublisher;
    }

    internal override void Leave() => _verification?.Cancel();

    internal void Refresh()
    {
        if (_settings == null) return;
        var state = _settings.Get<UpdaterSettings>();
        _syncing = true;
        CheckApplication.IsChecked = state.CheckDaily;
        _syncing = false;
        _available = state.Available > ApplicationConstants.Version ? state.Available : null;
        ReleaseLink.IsVisible = state.CheckDaily && _available != null;
        VerifyButton.IsVisible = ReleaseVerifier.Configured;
        var offer = Page.Services.GetRequiredService<UpdateChecker>().LatestPackage;
        var show = state.CheckDaily && state.LastSucceeded && offer != null && offer.Version == _available;
        ReleaseDetails.IsVisible = show;
        FetchButton.IsVisible = show && ReleaseVerifier.Configured && offer!.HasManifest;
        PublisherInfo.Text = !ReleaseVerifier.Configured ? UiText.ManagerNoPublisher :
            show && !offer!.HasManifest ? UiText.ManagerMissingProof : UiText.ManagerVerifyInfo;
        if (show && offer != null)
        {
            var size = offer.Length > 0 ? ArchiveSize.Format(offer.Length) : UiText.VUnknown;
            ReleaseDetails.Text = UiMessage.Format(UiText.ManagerStableRelease, offer.Name, size) +
                Environment.NewLine + UpdateChecker.Page(offer.Version) + Environment.NewLine + offer.Notes;
        }
        UpdateStatus.IsVisible = state.CheckDaily && state.LastAttempt.HasValue;
        UpdateStatus.Text = !state.LastSucceeded ? UiText.ManagerReleaseUnavailable :
            _available == null ? UiText.ManagerCurrent : UiMessage.Format(UiText.ManagerAvailable, _available);
    }

    private void OnCheckChanged(object? sender, RoutedEventArgs e)
    {
        if (_settings == null || _syncing) return;
        var enabled = CheckApplication.IsChecked == true;
        _settings.Update<UpdaterSettings>(old => old with { CheckDaily = enabled });
        Refresh();
        if (!enabled)
        {
            _verification?.Cancel();
            return;
        }
        UiOperation.Run(this, async () =>
        {
            await Page.Session.CheckManagerAsync().ConfigureAwait(true);
            Refresh();
        });
    }

    private void OpenRelease(object? sender, RoutedEventArgs e)
    {
        if (_available == null) return;
        Page.Services.GetRequiredService<IOSInterop>().OpenUri(UpdateChecker.Page(_available));
    }

    private void FetchPackage(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (_verification is { } active)
        {
            await active.CancelAsync().ConfigureAwait(true);
            return;
        }
        if (Page.Host == null || !ReleaseVerifier.Configured || CheckApplication.IsChecked != true ||
            Page.Services.GetRequiredService<UpdateChecker>().LatestPackage is not { HasManifest: true } offer ||
            offer.Version != _available) return;

        using var cancellation = new CancellationTokenSource();
        _verification = cancellation;
        var token = cancellation.Token;
        FetchButton.Content = UiText.Cancel;
        VerifyButton.IsEnabled = false;
        ResultMessage.IsVisible = false;
        try
        {
            var selected = await Page.Host.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = UiText.ManagerFetchPackage,
                AllowMultiple = false,
            }).ConfigureAwait(true);
            if (token.IsCancellationRequested || selected.Count != 1 || selected[0].TryGetLocalPath() is not { } folder ||
                Page.Services.GetRequiredService<UpdateChecker>().LatestPackage != offer || CheckApplication.IsChecked != true) return;
            var path = await Task.Run(() => ReleaseVerifier.DownloadAsync(offer, ApplicationConstants.Version, folder, token), token)
                .ConfigureAwait(true);
            if (!token.IsCancellationRequested) ReportVerification(UiMessage.Format(UiText.ManagerSavedPackage, path), true);
        }
        catch (Exception error) when (NexusMods.App.UI.Windows.SupportDialog.CanReport(error))
        {
            if (!token.IsCancellationRequested) ReportVerification(VerificationError(error), false);
        }
        finally
        {
            _verification = null;
            FetchButton.Content = UiText.ManagerFetchPackage;
            VerifyButton.IsEnabled = true;
        }
    });

    private static string VerificationError(Exception error) => error switch
    {
        System.Security.Cryptography.CryptographicException => UiText.ManagerDamagedPackage,
        InvalidDataException or System.Text.DecoderFallbackException => UiText.ManagerBadProof,
        _ => UiText.ManagerNotVerified,
    };

    private void VerifyFile(object? sender, RoutedEventArgs e) => UiOperation.Run(this, VerifyFileAsync);

    private async Task VerifyFileAsync()
    {
        if (_verification != null || Page.Host == null || !ReleaseVerifier.Configured) return;
        using var cancellation = new CancellationTokenSource();
        _verification = cancellation;
        var token = cancellation.Token;
        VerifyButton.IsEnabled = false;
        FetchButton.IsEnabled = false;
        ResultMessage.IsVisible = false;
        try
        {
            var files = await Page.Host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiText.ManagerVerify,
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("NMA2") { Patterns = ["*.zip", "*.AppImage"] }],
            }).ConfigureAwait(true);
            if (token.IsCancellationRequested || files.Count != 1 || files[0].TryGetLocalPath() is not { } path) return;

            if (_available != null && !UpdateChecker.IsDistribution(Path.GetFileName(path), _available))
                throw new InvalidDataException("Unexpected release filename");
            var package = Page.Services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path);
            await Task.Run(() => ReleaseVerifier.VerifyAsync(package, token), token).ConfigureAwait(true);
            if (!token.IsCancellationRequested) ReportVerification(UiText.ManagerVerified, true);
        }
        catch (Exception error) when (NexusMods.App.UI.Windows.SupportDialog.CanReport(error))
        {
            if (!token.IsCancellationRequested) ReportVerification(VerificationError(error), false);
        }
        finally
        {
            _verification = null;
            VerifyButton.IsEnabled = true;
            FetchButton.IsEnabled = true;
        }
    }

    private void ReportVerification(string text, bool success)
    {
        ResultMessage.Text = text;
        ResultMessage.Foreground = Brush.Parse(success ? "#8FE9D2" : "#FFA7B9");
        ResultMessage.IsVisible = true;
    }
}
