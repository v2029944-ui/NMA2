using System.Diagnostics;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Settings;
using NexusMods.Features.Updates;
using NexusMods.Sdk.Settings;
using NexusMods.Networking.GitHub;
using NexusMods.Paths;
using NexusMods.Sdk;
using R3;

namespace NexusMods.App.UI.Overlays.Updater;

[UsedImplicitly]
public class UpdaterViewModel : AOverlayViewModel<IUpdaterViewModel>, IUpdaterViewModel
{
    public ReactiveCommand CommandClose { get; }
    public ReactiveCommand CommandOpenReleaseInBrowser { get; }
    public ReactiveCommand CommandDownloadReleaseAssetInBrowser { get; }
    public bool HasAsset { get; }
    public Version CurrentVersion { get; }
    public Version LatestVersion { get; }
    public InstallationMethod InstallationMethod { get; }

    internal UpdaterViewModel(
        IOSInterop osInterop,
        ISettingsManager settingsManager,
        InstallationMethod installationMethod,
        Version currentVersion,
        Version latestVersion,
        Uri releaseWebUri,
        Uri? assetDownloadUri)
    {
        CommandClose = new ReactiveCommand(_ => base.Close());

        CommandOpenReleaseInBrowser = new ReactiveCommand(_ => osInterop.OpenUri(releaseWebUri));
        CommandDownloadReleaseAssetInBrowser = Observable.Return(assetDownloadUri is not null).ToReactiveCommand(_ => osInterop.OpenUri(assetDownloadUri!));

        HasAsset = assetDownloadUri is not null;
        CurrentVersion = currentVersion;
        LatestVersion = latestVersion;
        InstallationMethod = installationMethod;
    }

    public static async ValueTask<IUpdaterViewModel?> CreateIfNeeded(IServiceProvider serviceProvider, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var currentVersion = ApplicationConstants.Version;
        var installationMethod = ApplicationConstants.InstallationMethod;
        var os = OSInformation.Shared;

        if (!UpdateChecker.ShouldCheckForUpdate(currentVersion, installationMethod)) return null;
        var settingsManager = serviceProvider.GetRequiredService<ISettingsManager>();
        var now = DateTimeOffset.UtcNow;
        if (!settingsManager.Get<UpdaterSettings>().IsDue(now)) return null;
        var updateChecker = serviceProvider.GetRequiredService<UpdateChecker>();
        if (!updateChecker.ReserveCheck(settingsManager, now)) return null;

        var release = await updateChecker.FetchUpdateReleaseAsync(currentVersion, os, installationMethod, cancellationToken).ConfigureAwait(true);
        if (release is null) return null;

        if (!release.TryGetVersion(out var latestVersion)) throw new UnreachableException();
        var preferences = settingsManager.Get<UpdaterSettings>();
        if (!preferences.CheckDaily || preferences.VersionToSkip.Equals(latestVersion)) return null;

        updateChecker.TryGetMatchingReleaseAsset(release, os, installationMethod, out var releaseAsset);

        var signedFilesListed = ReleaseVerifier.Configured &&
            release.Assets.Any(a => string.Equals(a?.Name, "SHA256SUMS", StringComparison.Ordinal)) &&
            release.Assets.Any(a => string.Equals(a?.Name, "SHA256SUMS.minisig", StringComparison.Ordinal));

        return new UpdaterViewModel(
            osInterop: serviceProvider.GetRequiredService<IOSInterop>(),
            settingsManager: settingsManager,
            installationMethod: installationMethod,
            currentVersion: currentVersion,
            latestVersion: latestVersion,
            releaseWebUri: UpdateChecker.Page(latestVersion),
            assetDownloadUri: signedFilesListed ? UpdateChecker.Download(latestVersion, releaseAsset) : null
        );
    }
}
