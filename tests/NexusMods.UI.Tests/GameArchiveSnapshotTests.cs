using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GameArchiveSnapshotTests(AvaloniaApp app)
{
    private sealed class Source : GameArchiveSource
    {
        internal int Reads;

        protected override Task<ArchiveInspection> InspectAsync(string path, CancellationToken cancellationToken)
        {
            var index = Interlocked.Increment(ref Reads);
            return Task.FromResult(new ArchiveInspection
            {
                Complete = true,
                Name = index == 1 ? "First" : "Second",
                Status = UiText.PkgComplete,
                ReasonCode = "RE_NATIVE_BLOCKED",
                PrimaryMessage = UiText.PkgNative,
                Homepage = new Uri("https://example.invalid/archive"),
            });
        }
    }

    private sealed class Session(Source source) : GamePreviewSession(new GamePreview(
        GameId.From("Fixture.History"), "Fixture", Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>()))
    {
        public override GameArchiveSource Archives => source;

        protected override Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Unexpected game discovery");
    }

    [Fact]
    public async Task APreviousResultRetainsItsWarningAndRequiresAnExplicitRecheckBeforeUsingTheOldWebsite()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var source = new Source();
            var session = new Session(source);
            var panel = new GameArchivePanel { DataContext = session };
            var window = new Window { Width = 820, Height = 800, Content = panel };
            try
            {
                window.Show();
                panel.Bind(session, session.State);
                var origin = panel.FindControl<TextBlock>("OriginNote")!;
                var warning = panel.FindControl<TextBlock>("Risk")!;
                var title = panel.FindControl<TextBlock>("PackageName")!;
                var visit = panel.FindControl<Button>("Visit")!;
                var check = panel.FindControl<Button>("Recheck")!;
                panel.Open("one.zip");
                await WaitForTitle(title, "First");
                Assert.Equal(UiText.PkgOrigin, origin.Text);
                Assert.True(visit.IsEffectivelyVisible);
                Assert.Equal(UiText.PkgNative, warning.Text);
                Assert.True(warning.IsEffectivelyVisible);
                Assert.Equal(AutomationLiveSetting.Polite, warning.GetValue(AutomationProperties.LiveSettingProperty));
                panel.Bind(null, null);
                panel.Bind(session, session.State);
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                Assert.Equal(1, Volatile.Read(ref source.Reads));
                Assert.Equal("First", title.Text);
                Assert.Equal(UiText.PkgSnapshot, origin.Text);
                Assert.Equal(UiText.PkgNative, warning.Text);
                Assert.True(warning.IsEffectivelyVisible);
                Assert.False(visit.IsVisible);
                Assert.True(string.IsNullOrEmpty(AutomationProperties.GetName(visit)));
                Assert.True(check.IsEffectivelyEnabled);
                Assert.True(check.IsEffectivelyVisible);
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForTitle(title, "Second");
                Assert.Equal(2, Volatile.Read(ref source.Reads));
                Assert.Equal(UiText.PkgOrigin, origin.Text);
                Assert.True(visit.IsEffectivelyVisible);
            }
            finally
            {
                panel.FindControl<Button>("CloseArchive")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                panel.Bind(null, null);
                window.Close();
            }
        });
    }

    private static async Task WaitForTitle(TextBlock title, string expected)
    {
        var clock = Stopwatch.StartNew();
        while (title.Text != expected && clock.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10);
        Assert.Equal(expected, title.Text);
    }
}
