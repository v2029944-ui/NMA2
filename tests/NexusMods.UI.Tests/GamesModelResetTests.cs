using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Controls.GameWidget;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GamesModelResetTests(AvaloniaApp app)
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
        GameId.From("Fixture.ModelReset"), "Сброс модели", Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>()))
    {
        public override GameArchiveSource Archives => source;

        protected override Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
            CancellationToken cancellationToken) => Task.FromResult(new Observation(new GameInspection(
            DateTimeOffset.UnixEpoch, [], root, "ready", "1", [], [], [])));
    }

    private static IServiceCollection Services() =>
        Startup.AddTestServices(new ServiceCollection().AddLogging(),
            $"NmaModelReset-{Guid.NewGuid():N}", inMemory: true, GameStore.ManuallyAdded);

    [Fact]
    public async Task VisiblePanelWithoutPathKeepsHintAndReadsNothingWhenGenerationChanges()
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
                await UntilAsync(() => panel.IsEffectivelyVisible && session.State.Result is not null);
                await UntilAsync(() => Button(panel, "OpenArchive").IsEnabled);
                var initial = session.State.Generation;
                Assert.Equal(UiText.InspectTip, Summary(panel));
                Assert.False(Button(panel, "CloseArchive").IsVisible);
                Assert.False(Button(panel, "Recheck").IsVisible);

                // The card stays attached and visible while the session starts a new generation.
                await session.CheckAsync("second", force: true);
                await UntilAsync(() => !session.State.Reading && session.State.Generation == initial + 1);
                await WindowHost.Flush();
                Frame(window);

                Assert.Equal("second", session.State.Result?.Selected);
                Assert.True(panel.IsEffectivelyVisible);
                Assert.Equal(UiText.InspectTip, Summary(panel));
                Assert.True(string.IsNullOrEmpty(Title(panel)));
                Assert.False(Report(panel).IsVisible);
                Assert.False(Button(panel, "CloseArchive").IsVisible);
                Assert.False(Button(panel, "Recheck").IsVisible);
                Assert.True(Button(panel, "OpenArchive").IsEnabled);
                Assert.Equal(0, Volatile.Read(ref source.Reads));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task ActiveMyGamesViewDropsStaleCardsThroughNullAndBindsTheNextModel()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await using var services = Services().BuildServiceProvider();
        await WindowHost.OnUi(async () =>
        {
            var first = ActivatorUtilities.CreateInstance<MyGamesViewModel>(services);
            var view = new MyGamesView { DataContext = first };
            var window = new Window { Content = view, Width = 940, Height = 620 };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                window.Show();
                await DetectedAsync(first, timeout.Token);
                Frame(window);

                var detected = view.GetVisualDescendants().OfType<ItemsControl>()
                    .Single(x => x.Name == "DetectedGamesItemsControl");
                var supported = view.GetVisualDescendants().OfType<ItemsControl>()
                    .Single(x => x.Name == "SupportedGamesItemsControl");
                var preview = Named(view, "PreviewGamesControl");
                var allSupported = Named(view, "AllCurrentlySupportedGames");

                Assert.Same(first.InstalledGames, detected.ItemsSource);
                var before = view.GetVisualDescendants().OfType<GameWidget>().ToArray();
                Assert.NotEmpty(before);
                Assert.All(before, widget => Assert.Contains(widget.ViewModel!, first.InstalledGames));

                view.DataContext = null;
                await WindowHost.Flush();
                Frame(window);

                Assert.Null(detected.ItemsSource);
                Assert.Equal(0, detected.ItemCount);
                Assert.Empty(view.GetVisualDescendants().OfType<GameWidget>());
                Assert.False(preview.IsVisible);
                Assert.Null(supported.ItemsSource);
                Assert.False(allSupported.IsVisible);

                var second = ActivatorUtilities.CreateInstance<MyGamesViewModel>(services);
                view.DataContext = second;
                await DetectedAsync(second, timeout.Token);
                Frame(window);

                Assert.Same(second.InstalledGames, detected.ItemsSource);
                Assert.NotSame(first.InstalledGames, second.InstalledGames);
                Assert.Equal(second.InstalledGames.Count, detected.ItemCount);
                var after = view.GetVisualDescendants().OfType<GameWidget>().ToArray();
                Assert.NotEmpty(after);
                Assert.All(after, widget => Assert.Contains(widget.ViewModel!, second.InstalledGames));
                Assert.DoesNotContain(after, widget => widget.ViewModel is not null && first.InstalledGames.Contains(widget.ViewModel));
                Assert.DoesNotContain(after, widget => before.Contains(widget));
            }
            finally
            {
                window.Hide();
                window.Content = null;
            }
        });
    }

    private static async Task DetectedAsync(MyGamesViewModel page, CancellationToken token)
    {
        while (page.DetectionStatus == UiText.GamesSearching || page.InstalledGames.Count == 0)
            await Task.Delay(10, token);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        await WindowHost.Flush();
    }

    private static Control Named(Control root, string name) =>
        root.GetVisualDescendants().OfType<Control>().Single(x => x.Name == name);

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
