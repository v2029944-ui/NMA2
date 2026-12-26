using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ArchiveContinuityTests(AvaloniaApp app)
{
    private sealed record Read(string Name, CancellationToken Token)
    {
        internal TaskCompletionSource<ArchiveInspection> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // The source deliberately answers after cancellation, including with faults.
    private sealed class Source : GameArchiveSource
    {
        internal readonly ConcurrentQueue<Read> Reads = new();

        protected override Task<ArchiveInspection> InspectAsync(string path, CancellationToken cancellationToken)
        {
            var call = new Read(path, cancellationToken);
            Reads.Enqueue(call);
            return call.Completion.Task;
        }

        internal async Task<Read> NextAsync(string expected)
        {
            await UntilAsync(() => !Reads.IsEmpty);
            Assert.True(Reads.TryDequeue(out var call));
            Assert.Equal(expected, call.Name);
            return call;
        }
    }

    private sealed class Session() : GamePreviewSession(new GamePreview(
        GameId.From("Fixture.Continuity"), "Непрерывность", Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>()))
    {
        internal Source Reader { get; } = new();
        public override GameArchiveSource Archives => Reader;

        protected override Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
            CancellationToken cancellationToken) => Task.FromResult(new Observation(new GameInspection(
            DateTimeOffset.UnixEpoch, [], root, "fixture", "1", [], [], [])));
    }

    [Theory]
    [InlineData(true, "result", "before")]
    [InlineData(true, "io", "before")]
    [InlineData(true, "timeout", "before")]
    [InlineData(false, "result", "before")]
    [InlineData(false, "io", "before")]
    [InlineData(false, "timeout", "before")]
    [InlineData(true, "result", "after")]
    [InlineData(true, "io", "after")]
    [InlineData(true, "timeout", "after")]
    [InlineData(false, "result", "after")]
    [InlineData(false, "io", "after")]
    [InlineData(false, "timeout", "after")]
    public async Task UnfinishedReadResumesAfterDetachWithoutGenerationChangeAndTheOldReplyNeverWins(
        bool detach, string late, string order)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var session = new Session();
            var card = new GameInspectionCard { DataContext = session };
            var window = new Window { Width = 840, Height = 900, Content = card };
            try
            {
                window.Show();
                var panel = card.FindControl<GameArchivePanel>("ArchivePanel")
                    ?? throw new InvalidOperationException("ArchivePanel");
                await UntilAsync(() => panel.IsVisible && session.State.Result is not null);
                await UntilAsync(() => Button(panel, "OpenArchive").IsEnabled);
                var generation = session.State.Generation;

                panel.Open("same.zip");
                var abandoned = await session.Reader.NextAsync("same.zip");
                Assert.False(abandoned.Token.IsCancellationRequested);

                if (detach) window.Content = null;
                else card.IsVisible = false;
                await UntilAsync(() => !panel.IsVisible && abandoned.Token.IsCancellationRequested);
                Assert.True(string.IsNullOrEmpty(Title(panel)));
                Assert.True(string.IsNullOrEmpty(Summary(panel)));

                if (detach) window.Content = card;
                else card.IsVisible = true;

                // Without a generation change the panel picks the interrupted file up again by itself.
                var resumed = await session.Reader.NextAsync("same.zip");
                Assert.NotSame(abandoned, resumed);
                await UntilAsync(() => panel.IsVisible);
                Assert.Equal(generation, session.State.Generation);
                Assert.True(Button(panel, "CloseArchive").IsVisible);
                Assert.False(Button(panel, "Recheck").IsVisible);
                Assert.True(string.IsNullOrEmpty(Title(panel)));

                if (order == "after")
                {
                    resumed.Completion.SetResult(Result("Current"));
                    await UntilAsync(() => Title(panel) == "Current");
                    await UntilAsync(() => Button(panel, "Recheck").IsVisible && Button(panel, "Recheck").IsEnabled);
                    Assert.Equal("Read Current", Summary(panel));
                }

                switch (late)
                {
                    case "result": abandoned.Completion.SetResult(Result("Stale")); break;
                    case "io": abandoned.Completion.SetException(new IOException("stale-archive")); break;
                    default: abandoned.Completion.SetException(new TimeoutException("stale-archive")); break;
                }

                await WindowHost.Flush();
                Frame(window);
                Assert.Equal(generation, session.State.Generation);
                Assert.Empty(session.Reader.Reads);

                if (order == "before")
                {
                    Assert.True(string.IsNullOrEmpty(Title(panel)));
                    Assert.True(string.IsNullOrEmpty(Summary(panel)));
                    Assert.False(Report(panel).IsVisible);
                    Assert.False(Button(panel, "Recheck").IsVisible);
                    Assert.True(Button(panel, "CloseArchive").IsVisible);

                    resumed.Completion.SetResult(Result("Current"));
                    await UntilAsync(() => Title(panel) == "Current");
                    await UntilAsync(() => Button(panel, "Recheck").IsVisible && Button(panel, "Recheck").IsEnabled);
                }
                else
                {
                    Assert.Equal("Current", Title(panel));
                    Assert.Equal("Read Current", Summary(panel));
                    Assert.True(Button(panel, "Recheck").IsVisible && Button(panel, "Recheck").IsEnabled);
                }

                await WindowHost.Flush();
                Frame(window);
                Assert.Equal("Current", Title(panel));
                Assert.Equal("Read Current", Summary(panel));
                Assert.Equal(generation, session.State.Generation);
                Assert.Empty(session.Reader.Reads);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static ArchiveInspection Result(string title, ArchiveCover? cover = null, Uri? site = null,
        ImmutableArray<ArchiveInspectionLine> list = default)
    {
        if (list.IsDefault) list = [new ArchiveInspectionLine(0, "main", "target", 1, "Lua", ArchiveSection.Destinations, "script", null)];

        return new ArchiveInspection
        {
            Name = title,
            Status = "Read " + title,
            Complete = true,
            ReasonCode = "fixture",
            DeclaredCount = list.Length,
            Lines = list,
            Homepage = site,
            Cover = cover,
        };
    }

    private static Button Button(GameArchivePanel panel, string name) =>
        panel.FindControl<Button>(name) ?? throw new InvalidOperationException(name);

    private static StackPanel Report(GameArchivePanel panel) =>
        panel.FindControl<StackPanel>("Report") ?? throw new InvalidOperationException("Report");

    private static string? Title(GameArchivePanel panel) =>
        (panel.FindControl<TextBlock>("PackageName") ?? throw new InvalidOperationException("PackageName")).Text;

    private static string? Summary(GameArchivePanel panel) =>
        (panel.FindControl<TextBlock>("Summary") ?? throw new InvalidOperationException("Summary")).Text;

    private static async Task UntilAsync(Func<bool> ready)
    {
        var clock = Stopwatch.StartNew();
        while (!ready() && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(10);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        Assert.True(ready());
    }

    private static void Frame(Window window)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }
}
