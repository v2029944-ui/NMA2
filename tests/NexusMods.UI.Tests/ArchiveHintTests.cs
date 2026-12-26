using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ArchiveHintTests(AvaloniaApp app)
{
    private sealed class Source : GameArchiveSource
    {
        internal int Reads;

        protected override Task<ArchiveInspection> InspectAsync(string path, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Reads);
            throw new InvalidOperationException("No archive selected");
        }
    }

    private sealed class Session(Source source) : GamePreviewSession(new GamePreview(
        GameId.From("Fixture.Hint"), "Fixture", Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>()))
    {
        public override GameArchiveSource Archives => source;

        protected override Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
            CancellationToken cancellationToken) => Task.FromResult(new Observation(new GameInspection(
            DateTimeOffset.UnixEpoch, [], root, "ready", "1", [], [], [])));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task EmptySelectionHasAHintAfterReturn(bool detach, bool changeGeneration)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var source = new Source();
            var session = new Session(source);
            await session.CheckAsync("first", force: true);
            var card = new GameInspectionCard { DataContext = session };
            var window = new Window { Width = 840, Height = 900, Content = card };
            try
            {
                window.Show();
                var panel = card.FindControl<GameArchivePanel>("ArchivePanel")
                    ?? throw new InvalidOperationException("ArchivePanel");
                var summary = panel.FindControl<TextBlock>("Summary") ?? throw new InvalidOperationException("Summary");
                var open = panel.FindControl<Button>("OpenArchive") ?? throw new InvalidOperationException("OpenArchive");
                var retry = panel.FindControl<Button>("Recheck") ?? throw new InvalidOperationException("Recheck");
                var report = panel.FindControl<StackPanel>("Report") ?? throw new InvalidOperationException("Report");
                await UntilAsync(() => panel.IsVisible && open.IsEnabled);
                Assert.Equal(UiText.InspectTip, summary.Text);
                var original = session.State;
                if (detach) window.Content = null;
                else card.IsVisible = false;
                await UntilAsync(() => !panel.IsVisible);
                Assert.True(string.IsNullOrEmpty(summary.Text));

                if (changeGeneration) await session.CheckAsync("second", force: true);
                var expected = session.State;
                Assert.Equal(original.Generation + (changeGeneration ? 1 : 0), expected.Generation);
                Assert.Equal(changeGeneration ? "second" : "first", expected.Result?.Selected);
                if (detach) window.Content = card;
                else card.IsVisible = true;
                await UntilAsync(() => panel.IsVisible && open.IsEnabled);
                await WindowHost.Flush();
                Assert.Same(expected, session.State);
                Assert.Equal(UiText.InspectTip, summary.Text);
                Assert.False(retry.IsVisible);
                Assert.False(report.IsVisible);
                Assert.Equal(0, Volatile.Read(ref source.Reads));
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(10);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        Assert.True(condition());
    }
}
