using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Localization;
using BG3 = NexusMods.Games.Larian.BaldursGate3.BaldursGate3;
using Fallout = NexusMods.Games.CreationEngine.Fallout4.Fallout4;
using Skyrim = NexusMods.Games.CreationEngine.SkyrimSE.SkyrimSE;
using Kind = NexusMods.App.UI.LeftMenu.Items.ExtenderReview.Kind;
using Status = NexusMods.App.UI.LeftMenu.Items.ExtenderReview.Status;

namespace NexusMods.UI.Tests;

public sealed partial class GameSupportTests
{
    [Fact]
    public void ExtenderReviewUsesTheResourceFormatAndRequiresTheMatchingRuntimeLibrary()
    {
        var installed = ExtenderReview.ExtenderVersion(new Version(0, 2, 2, 6));
        Assert.Equal(new Version(2, 2, 6), installed);
        Assert.Null(ExtenderReview.ExtenderVersion(new Version(0, 0, 0, 0)));
        Assert.Null(ExtenderReview.ExtenderVersion(new Version(1, 2, 3)));
        var runtime = new Version(1, 6, 1170, 0);
        var ok = ExtenderReview.Evaluate(Kind.SKSE, GameStore.Steam, runtime, true, installed, installed);
        Assert.Equal(Status.Compatible, ok.Result);
        Assert.Equal("github.com", ok.Source.Host);
        Assert.Contains(UiText.GameReviewCompatible, ok.Describe("Skyrim"));
        Assert.Contains(ExtenderReview.TableDate, ok.Describe("Skyrim"));
        Assert.Equal(Status.Unknown, ExtenderReview.Evaluate(Kind.SKSE, GameStore.Steam, runtime, true, installed, null).Result);
        var other = new Version(2, 0, 20);
        Assert.Equal(Status.Incompatible, ExtenderReview.Evaluate(Kind.SKSE, GameStore.Steam, runtime, true, installed, other).Result);
        var updated = ExtenderReview.Evaluate(Kind.SKSE, GameStore.Steam, new Version(1, 7, 104), true, installed, installed);
        Assert.Equal(Status.Incompatible, updated.Result);
        Assert.Equal(new Version(2, 3, 1), updated.Expected);
        Assert.Equal("skse.silverlock.org", updated.Source.Host);
        Assert.Contains(UiText.GameReviewMismatch, updated.Describe("Skyrim"));
    }

    [Fact]
    public void ExtenderReviewSeparatesEditionsAndUnknownBuildsWithoutGuessing()
    {
        var runtime = new Version(1, 6, 1179);
        var installed = new Version(2, 2, 6);
        ExtenderReview Check(GameStore store) => ExtenderReview.Evaluate(Kind.SKSE, store, runtime, true, installed, installed);
        Assert.Equal(Status.Compatible, Check(GameStore.GOG).Result);
        Assert.Equal(Status.Incompatible, Check(GameStore.EGS).Result);
        Assert.Equal(Status.Incompatible, Check(GameStore.XboxGamePass).Result);
        foreach (var store in new[] { GameStore.Steam, GameStore.ManuallyAdded, GameStore.Unknown })
        {
            var unconfirmed = Check(store);
            Assert.Equal(Status.Unknown, unconfirmed.Result);
            Assert.Null(unconfirmed.Expected);
            Assert.Contains(UiText.GameReviewUnknown, unconfirmed.Describe("Skyrim"));
        }
        Assert.Null(ExtenderReview.Identify(GameId.From("test-unsupported")));
    }

    [Fact]
    public void FalloutAndBaldursGateNeverTreatLoaderPresenceAsProof()
    {
        var f4 = ExtenderReview.ExtenderVersion(new Version(0, 0, 7, 2));
        Assert.Equal(new Version(0, 7, 2), f4);
        var supported = ExtenderReview.Evaluate(Kind.F4SE, GameStore.Steam, new Version(1, 10, 984, 32), true, f4, f4);
        Assert.Equal(Status.Compatible, supported.Result);
        Assert.Equal("f4se.silverlock.org", supported.Source.Host);
        Assert.Equal(Status.Incompatible, ExtenderReview.Evaluate(Kind.F4SE, GameStore.Steam,
            new Version(1, 11, 240), true, f4, f4).Result);
        Assert.Equal(Status.Unknown, ExtenderReview.Evaluate(Kind.F4SE, GameStore.Steam,
            new Version(1, 99, 400), true, f4, f4).Result);
        var updater = new Version(5, 0, 0, 0);
        ExtenderReview Bg(int revision) => ExtenderReview.Evaluate(Kind.BG3SE, GameStore.GOG,
            new Version(4, 1, 1, revision), true, updater, null);
        Assert.Equal(Status.Incompatible, Bg(4061075).Result);
        var patchFive = Bg(4061076);
        Assert.Equal(Status.Unknown, patchFive.Result);
        Assert.Contains("Norbyte/bg3se", patchFive.Source.AbsolutePath);
        Assert.Contains(UiText.GameReviewBg, patchFive.Describe("BG3"));
        Assert.Equal(Status.Unknown, Bg(4500).Result);
    }

    [Fact]
    public async Task ExtenderInspectionRefreshesFromDiskWithoutExecutingOrReplacingFiles()
    {
        var capture = new CaptureRunner();
        await using var service = Open(capture);
        foreach (var (game, main, loader, kind) in new[]
                 {
                     (Find<Skyrim>(service), "SkyrimSE.exe", "skse64_loader.exe", Kind.SKSE),
                     (Find<Fallout>(service), "Fallout4.exe", "f4se_loader.exe", Kind.F4SE),
                     (Find<BG3>(service), "bin/bg3.exe", "bin/DWrite.dll", Kind.BG3SE),
                 })
        {
            var exe = await Seed(game, main, "fixture");
            var missing = Assert.IsType<ExtenderReview>(ExtenderReview.Inspect(game));
            Assert.Equal(kind, missing.Extender);
            Assert.Equal(Status.Missing, missing.Result);
            Assert.Contains(UiText.GameReviewMissing, missing.Describe(main));
            var file = await Seed(game, loader, "fake");
            var unknown = Assert.IsType<ExtenderReview>(ExtenderReview.Inspect(game));
            Assert.Equal(Status.Unknown, unknown.Result);
            Assert.Null(unknown.Installed);
            Assert.Equal("fake", await file.ReadAllTextAsync());
            Assert.Equal("fixture", await exe.ReadAllTextAsync());
        }
        Assert.Null(capture.LastCommand);
    }

    [Fact]
    public async Task ExtensionCheckRunsAfterProfileDeploymentAndCanCancelBeforeStarting()
    {
        var capture = new CaptureRunner();
        await using var service = Open(capture);
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        await Install(service, profile.LoadoutId, ("Test.esp", Plugin(false, false)));
        var manager = service.GetRequiredService<IToolManager>();
        var reviewed = Assert.IsAssignableFrom<IReviewedToolManager>(manager);
        var tool = manager.GetTools(profile).OfType<IRunGameTool>().First();
        var calls = 0;
        await reviewed.RunReviewedAsync(tool, profile, service.GetRequiredService<IJobMonitor>(),
            _ => Task.FromResult(true), installation =>
            {
                calls++;
                Assert.True(installation.Locations[LocationId.Game].Path.Combine("Data/Test.esp").FileExists);
                return Task.FromResult(false);
            }, CancellationToken.None);
        Assert.Equal(1, calls);
        Assert.Null(capture.LastCommand);
    }
}
