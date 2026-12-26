using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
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
public sealed class ArchiveReentryTests(AvaloniaApp app)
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
        GameId.From("Fixture.Archive"), "Проверка", Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>()))
    {
        internal Source Reader { get; } = new();
        public override GameArchiveSource Archives => Reader;

        protected override Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
            CancellationToken cancellationToken) => Task.FromResult(new Observation(new GameInspection(
            DateTimeOffset.UnixEpoch, [], root, "fixture", "1", [], [], [])));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ReturningAfterInstallationChangeRequiresManualRecheck(bool detach, bool completed)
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
                var initial = session.State.Generation;
                panel.Open("same.zip");
                var old = await session.Reader.NextAsync("same.zip");
                if (completed)
                {
                    old.Completion.SetResult(Result("Prior"));
                    await UntilAsync(() => Title(panel) == "Prior");
                }

                if (detach) window.Content = null;
                else card.IsVisible = false;
                await UntilAsync(() => !panel.IsVisible);
                if (!completed) await UntilAsync(() => old.Token.IsCancellationRequested);
                Assert.True(string.IsNullOrEmpty(Title(panel)));
                await session.CheckAsync("other-root", force: true);
                Assert.True(session.State.Generation > initial);
                if (detach) window.Content = card;
                else card.IsVisible = true;
                await UntilAsync(() => panel.IsVisible && Summary(panel) == UiText.PkgRefresh);
                AssertInvalidated(panel, session);
                if (!completed)
                {
                    old.Completion.SetResult(Result("Stale"));
                    await WindowHost.Flush();
                    Frame(window);
                    AssertInvalidated(panel, session);
                }

                Click(panel, "Recheck");
                var fresh = await session.Reader.NextAsync("same.zip");
                fresh.Completion.SetResult(Result("Current"));
                await UntilAsync(() => Title(panel) == "Current");
                Assert.Equal("Read Current", Summary(panel));
                Assert.Empty(session.Reader.Reads);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void AssertInvalidated(GameArchivePanel panel, Session session)
    {
        Assert.True(string.IsNullOrEmpty(Title(panel)));
        Assert.Equal(UiText.PkgRefresh, Summary(panel));
        Assert.False(Get<StackPanel>(panel, "Report").IsVisible);
        Assert.False(Get<Button>(panel, "Visit").IsVisible);
        Assert.False(Get<Button>(panel, "ShowCover").IsVisible);
        Assert.True(Get<Button>(panel, "Recheck").IsVisible);
        Assert.True(Get<Button>(panel, "Recheck").IsEnabled);
        Assert.Empty(session.Reader.Reads);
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

    private static void Click(GameArchivePanel panel, string name)
    {
        var button = Get<Button>(panel, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static T Get<T>(GameArchivePanel panel, string name) where T : Control =>
        panel.FindControl<T>(name) ?? throw new InvalidOperationException(name);

    private static string? Title(GameArchivePanel panel) => Get<TextBlock>(panel, "PackageName").Text;
    private static string? Summary(GameArchivePanel panel) => Get<TextBlock>(panel, "Summary").Text;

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
