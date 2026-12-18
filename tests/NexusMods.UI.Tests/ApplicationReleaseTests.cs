using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Overlays.Updater;
using NexusMods.App.UI.Settings;
using NexusMods.Networking.GitHub;
using NexusMods.Networking.GitHub.DTOs;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Settings;
using NSubstitute;

namespace NexusMods.UI.Tests;

public class ApplicationReleaseTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MultipleWindowsCannotReserveTwoRequestsWithinOneDay()
    {
        var settings = Settings();
        using var services = new ServiceCollection().BuildServiceProvider();
        var checker = new UpdateChecker(services);

        Assert.False(checker.ReserveCheck(settings, Epoch));
        settings.Update<UpdaterSettings>(old => old with { CheckDaily = true });
        Assert.True(checker.ReserveCheck(settings, Epoch));
        Assert.False(checker.ReserveCheck(settings, Epoch));
        // A window can read the clock just before another one acquires the lock.
        Assert.False(checker.ReserveCheck(settings, Epoch.AddTicks(-1)));
        Assert.False(checker.ReserveCheck(settings, Epoch.AddDays(1).AddTicks(-1)));
        Assert.True(checker.ReserveCheck(settings, Epoch.AddDays(1)));
        Assert.Equal(Epoch.AddDays(1), settings.Get<UpdaterSettings>().LastAttempt);
    }

    [Fact]
    public async Task OnlyPublishedDistributionsCanBeOfferedAndLinksAreSpecificToNma2()
    {
        var settings = Settings();
        var api = Substitute.For<IGitHubApi>();
        var expected = Tagged("0.6.1");
        var package = expected.Assets[0];
        Release[] releases =
        [
            Tagged("0.8.0") with { IsDraft = true },
            Tagged("0.7.0") with { IsPrerelease = true },
            Tagged("0.6.9") with { Assets = [package] },
            Tagged("0.6.8") with { Assets = [package with { Name = "NMA2-0.6.8-symbols.zip" }] },
            Tagged("0.5.3"),
            expected,
            Tagged("0.6.0"),
        ];
        api.FetchReleases("v2029944-ui", "NMA2", Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult<Release[]?>(releases));
        using var services = new ServiceCollection().AddSingleton(api).AddSingleton(settings).BuildServiceProvider();
        var checker = new UpdateChecker(services);

        Assert.Same(expected, await checker.FetchUpdateReleaseAsync(new Version(0, 5, 3)));
        var version = new Version(0, 6, 1);
        Assert.True(settings.Get<UpdaterSettings>().LastSucceeded);
        Assert.Equal(version, settings.Get<UpdaterSettings>().Available);
        Assert.Equal("https://github.com/v2029944-ui/NMA2/releases/tag/v0.6.1", UpdateChecker.Page(version).AbsoluteUri);
        Assert.Equal("https://github.com/v2029944-ui/NMA2/releases/download/v0.6.1/NMA2-0.6.1-win-x64-selfcontained.zip",
            UpdateChecker.Download(version, package)?.AbsoluteUri);
        Assert.Null(UpdateChecker.Download(version, Tagged("0.6.0").Assets[0]));
        Assert.True(checker.TryGetMatchingReleaseAsset(expected, new OSInformation(OSPlatform.Linux),
            InstallationMethod.AppImage, out var linux));
        Assert.Same(expected.Assets[1], linux);
        Assert.Null(await checker.FetchUpdateReleaseAsync(version));
        Assert.Null(settings.Get<UpdaterSettings>().Available);
    }

    [Fact]
    public async Task CancellationBeforeARequestLeavesThePreviousResultUntouched()
    {
        var settings = Settings();
        var earlier = new Version(0, 5, 4);
        settings.Update<UpdaterSettings>(old => old with { Available = earlier });
        var api = Substitute.For<IGitHubApi>();
        using var services = new ServiceCollection().AddSingleton(api).AddSingleton(settings).BuildServiceProvider();
        var checker = new UpdateChecker(services);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await checker.FetchUpdateReleaseAsync(new Version(0, 5, 3), cts.Token));
        await api.DidNotReceive().FetchReleases(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        Assert.Equal(earlier, settings.Get<UpdaterSettings>().Available);
    }

    private static ISettingsManager Settings()
    {
        var current = new UpdaterSettings();
        var settings = Substitute.For<ISettingsManager>();
        settings.Get<UpdaterSettings>().Returns(_ => current);
        settings.Update(Arg.Any<Func<UpdaterSettings, UpdaterSettings>>())
            .Returns(call => current = call.Arg<Func<UpdaterSettings, UpdaterSettings>>()(current));
        return settings;
    }

    private static Release Tagged(string version)
    {
        Asset Make(string variant) => new("", 1, $"NMA2-{version}-{variant}", "", "uploaded", 42, 0,
            Epoch, Epoch, "https://github.com/ignored/download");

        return new Release("", "", "", 1, "v" + version, "main", version, false, false, Epoch, Epoch,
            [Make("win-x64-selfcontained.zip"), Make("linux-x64.AppImage")], "", "", "");
    }
}
