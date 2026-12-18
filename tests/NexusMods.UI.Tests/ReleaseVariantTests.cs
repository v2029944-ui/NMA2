using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Overlays.Updater;
using NexusMods.Networking.GitHub;
using NexusMods.Networking.GitHub.DTOs;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Settings;
using NSubstitute;

namespace NexusMods.UI.Tests;

public sealed class ReleaseVariantTests
{
    [Theory]
    [InlineData(false, false, InstallationMethod.Archive, "win-x64-selfcontained.zip")]
    [InlineData(true, false, InstallationMethod.Archive, "win-x64-framework-dependent.zip")]
    [InlineData(false, true, InstallationMethod.Archive, "linux-x64.zip")]
    [InlineData(false, true, InstallationMethod.AppImage, "linux-x64.AppImage")]
    public async Task ANewerIncompleteReleaseCannotHideTheLastUsablePackage(bool light, bool linux,
        InstallationMethod method, string desired)
    {
        string[] formats = ["win-x64-selfcontained.zip", "win-x64-framework-dependent.zip", "linux-x64.zip", "linux-x64.AppImage"];
        var time = DateTimeOffset.UnixEpoch;
        Release Build(string version, IEnumerable<string> variants) => new("", "", "", 1, $"v{version}", "main",
            version, false, false, time, time, variants.Select(variant => new Asset("", 1, $"NMA2-{version}-{variant}",
                "", "uploaded", 42, 0, time, time, "https://github.com/ignored/download")).ToArray(), "", "", "");

        var supported = Build("0.6.1", formats);
        var other = Build("0.6.2", formats.Where(name => name != desired));
        var api = Substitute.For<IGitHubApi>();
        api.FetchReleases("v2029944-ui", "NMA2", Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult<Release[]?>([other, supported]));
        using var services = new ServiceCollection().AddSingleton(api)
            .AddSingleton(Substitute.For<ISettingsManager>()).BuildServiceProvider();
        var checker = new UpdateChecker(services) { FrameworkDependent = light };
        var os = new OSInformation(linux ? OSPlatform.Linux : OSPlatform.Windows);
        Assert.False(checker.TryGetMatchingReleaseAsset(other, os, method, out _));
        Assert.Same(supported, await checker.FetchUpdateReleaseAsync(new Version(0, 5, 3), os, method));
        Assert.True(checker.TryGetMatchingReleaseAsset(supported, os, method, out var asset));
        Assert.Equal($"NMA2-0.6.1-{desired}", asset.Name);
        Assert.Null(await checker.FetchUpdateReleaseAsync(new Version(0, 6, 1), os, method));
    }
}
