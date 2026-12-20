using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Settings;
using NexusMods.Features.Updates;
using NexusMods.Networking.GitHub;
using NexusMods.Networking.GitHub.DTOs;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Settings;

namespace NexusMods.App.UI.Overlays.Updater;

public sealed class UpdateChecker(IServiceProvider services)
{
    private const string Organization = "v2029944-ui";
    private const string Repository = "NMA2";
    private const string Releases = "https://github.com/" + Organization + "/" + Repository + "/releases/";
    private readonly Lock _gate = new();
    internal ReleaseBundle? LatestPackage { get; private set; }

    public static bool ShouldCheckForUpdate() => ShouldCheckForUpdate(ApplicationConstants.Version, ApplicationConstants.InstallationMethod);

    public static bool ShouldCheckForUpdate(Version currentVersion, InstallationMethod installationMethod) =>
        currentVersion is { Build: >= 0 } && installationMethod is not (InstallationMethod.Flatpak or InstallationMethod.PackageManager);

    internal static Uri Page(Version version) => new($"{Releases}tag/v{version.ToString(3)}");

    internal static Uri? Download(Version version, Asset? asset)
    {
        var name = asset?.Name;
        if (name is null || !IsDistribution(name, version)) return null;
        return new Uri($"{Releases}download/v{version.ToString(3)}/{name}");
    }

    internal static bool IsDistribution(string name, Version version)
    {
        return ReleaseBundle.IsDistribution(name, version);
    }

    internal bool ReserveCheck(ISettingsManager settings, DateTimeOffset now)
    {
        // Multiple windows and a change of preference may arrive on the same dispatcher turn.
        lock (_gate)
        {
            var current = settings.Get<UpdaterSettings>();
            if (!current.IsDue(now)) return false;
            settings.Update<UpdaterSettings>(old => old with { LastAttempt = now, LastSucceeded = false });
            return true;
        }
    }

    public ValueTask<Release?> FetchUpdateReleaseAsync(Version currentVersion, CancellationToken cancellationToken = default) =>
        FetchUpdateReleaseAsync(currentVersion, OSInformation.Shared, InstallationMethod.Manually, cancellationToken);

    internal async ValueTask<Release?> FetchUpdateReleaseAsync(Version currentVersion, IOSInformation os,
        InstallationMethod installationMethod, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var client = services.GetRequiredService<IGitHubApi>();
        if (client.AuthenticationHeader != null) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var releases = await client.FetchReleases(Organization, Repository, cancellationToken: deadline.Token).ConfigureAwait(false);
        deadline.Token.ThrowIfCancellationRequested();
        if (releases is not { Length: > 0 }) return null;

        Release? result = null;
        var latest = currentVersion;
        foreach (var item in releases)
        {
            if (item is not { IsDraft: false, IsPrerelease: false, Assets: not null }) continue;
            if (!item.TryGetVersion(out var version) || version.Build < 0 || version.Revision >= 0 ||
                !string.Equals(item.TagName, $"v{version.ToString(3)}", StringComparison.Ordinal) ||
                version <= latest || !item.Assets.Any(a => a?.Name != null && IsDistribution(a.Name, version))) continue;
            if (installationMethod is InstallationMethod.Archive or InstallationMethod.AppImage &&
                !TryGetMatchingReleaseAsset(item, os, installationMethod, out _)) continue;
            latest = version;
            result = item;
        }
        LatestPackage = null;
        if (result != null && TryGetMatchingReleaseAsset(result, os, installationMethod, out var asset))
        {
            bool Unique(string name) =>
                result.Assets.Count(a => string.Equals(a?.Name, name, StringComparison.Ordinal)) == 1 &&
                result.Assets.Any(a => a is { State: "uploaded", Size: > 0 } && string.Equals(a.Name, name, StringComparison.Ordinal));
            var notes = (result.Body ?? string.Empty).Trim();
            LatestPackage = new ReleaseBundle(latest, asset.Name, asset.Size,
                notes.Length <= 2048 ? notes : notes[..2048] + "…",
                Unique(asset.Name) && Unique("SHA256SUMS") && Unique("SHA256SUMS.minisig"));
        }
        services.GetRequiredService<ISettingsManager>().Update<UpdaterSettings>(old => old with
        {
            LastSucceeded = true,
            Available = result is null ? null : latest,
        });
        return result;
    }

    public bool TryGetMatchingReleaseAsset(Release release, IOSInformation os, InstallationMethod installationMethod, [NotNullWhen(true)] out Asset? releaseAsset)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentNullException.ThrowIfNull(os);
        if (release.Assets.Count == 0)
        {
            releaseAsset = null;
            return false;
        }

        foreach (var asset in release.Assets)
        {
            if (asset?.Name is null || !release.TryGetVersion(out var version) || version.Build < 0 ||
                !IsDistribution(asset.Name, version) || !Matches(asset.Name, os, installationMethod)) continue;
            if (os.IsWindows && !asset.Name.EndsWith(FrameworkDependent ? "-framework-dependent.zip" : "-selfcontained.zip",
                    StringComparison.Ordinal)) continue;

            releaseAsset = asset;
            return true;
        }

        releaseAsset = null;
        return false;
    }

    internal bool FrameworkDependent { get; init; } = AppContext.TryGetSwitch("NMA2.FrameworkDependent", out var light) && light;

    private static readonly Extension ArchiveExtension = new(".zip");
    private static readonly Extension InnoSetupExtension = new(".exe");
    private static readonly Extension AppImageExtension = new(".AppImage");

    internal static bool Matches(RelativePath fileName, IOSInformation os, InstallationMethod installationMethod)
    {
        if (installationMethod is InstallationMethod.InnoSetup && os.IsWindows) return fileName.Extension.Equals(InnoSetupExtension);
        if (installationMethod is InstallationMethod.AppImage && os.IsLinux) return fileName.Extension.Equals(AppImageExtension);

        if (installationMethod is InstallationMethod.Archive)
        {
            if (!fileName.Extension.Equals(ArchiveExtension)) return false;
            if (os.IsWindows) return fileName.Path.Contains(".win-", StringComparison.OrdinalIgnoreCase) ||
                fileName.Path.Contains("-win-x64-", StringComparison.Ordinal);
            if (os.IsLinux) return fileName.Path.Contains(".linux-", StringComparison.OrdinalIgnoreCase) ||
                fileName.Path.EndsWith("-linux-x64.zip", StringComparison.Ordinal);

            // not supported
            return false;
        }

        // not supported
        return false;
    }
}
