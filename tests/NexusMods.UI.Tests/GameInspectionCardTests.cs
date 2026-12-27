using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GameInspectionCardTests(AvaloniaApp app)
{
    private const string Root = "Игровая библиотека / Тестовая установка / С проверкой кириллицы и длинного имени";
    private const string Status = "Обнаружена тестовая копия";

    private sealed class Reader() : GamePreviewSession(new GamePreview(
        GameId.From("Fixture.Inspection"), "Тестовая игра", Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>()))
    {
        public TaskCompletionSource<GameInspection> Reply { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
            CancellationToken cancellationToken)
        {
            var description = await Reply.Task.WaitAsync(cancellationToken);
            return new Observation(description, "fixture");
        }
    }

    private static GameInspection Report() => new(DateTimeOffset.UnixEpoch, [Root], Root, Status, "1.2.3",
        [new InspectionFact("Lua", UiText.InspectNoRecord), new InspectionFact("PAK", UiText.InspectUnknownMode),
            new InspectionFact("Lua + PAK", UiText.InspectUnverified)],
        [new InspectionFact("BuildID", "107")], [new InspectionFact("Example", new string('A', 64))]);

    [Fact]
    public async Task SlowReadIsCancellableFromTheKeyboardAndQuickResultsReplaceOnlyTheirOwnFrame()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            // Process any pending host batch before the target controls exist.
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);

            var reader = new Reader();
            var card = new GameInspectionCard { DataContext = reader };
            var window = new Window { Width = 820, Height = 720, Content = card };
            try
            {
                window.Show();
                Frame(window);
                var refresh = Find<Button>(card, "RefreshInspection");
                var stop = Find<Button>(card, "CancelInspection");
                var progress = Find<TextBlock>(card, "ReadProgress");
                var summary = Find<TextBlock>(card, "ResultSummary");
                Assert.True(reader.State.Reading);
                Assert.False(refresh.IsEffectivelyEnabled);
                Assert.False(Find<Button>(card, "Locate").IsEffectivelyEnabled);
                Assert.True(string.IsNullOrEmpty(summary.Text));
                var first = refresh.Bounds;
                await UntilAsync(() => stop.IsEffectivelyVisible && progress.Opacity == 1);
                Frame(window);
                Assert.True(stop.IsEffectivelyEnabled);
                Assert.Equal(first, refresh.Bounds);
                Assert.True(stop.Focus());
                stop.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = stop });
                Frame(window);
                Assert.False(reader.State.Reading);
                Assert.Equal(UiText.Cancelled, summary.Text);
                Assert.True(refresh.IsEffectivelyEnabled);
                Assert.False(stop.IsEffectivelyVisible);
                Assert.False(progress.IsEffectivelyVisible);
                reader.Reply.SetResult(Report());
                refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0d, progress.Opacity);
                Assert.False(stop.IsEffectivelyVisible);
                await UntilAsync(() => summary.Text?.Contains(Status, StringComparison.Ordinal) == true);
                Frame(window);
                Assert.Contains("1.2.3", summary.Text, StringComparison.Ordinal);
                Assert.False(progress.IsEffectivelyVisible);
                Assert.True(refresh.IsEffectivelyEnabled);
                Assert.Equal(Root, Find<SelectableTextBlock>(card, "SelectedRoot").Text);

                reader.Reply = new TaskCompletionSource<GameInspection>(TaskCreationOptions.RunContinuationsAsynchronously);
                refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(reader.State.Reading);
                Assert.False(Find<SelectableTextBlock>(card, "SelectedRoot").IsVisible);
                Assert.True(string.IsNullOrEmpty(summary.Text));
                reader.Reply.SetException(new IOException("private-marker"));
                await UntilAsync(() => summary.Text == UiText.InspectUnavailable);
                Frame(window);
                Assert.True(refresh.IsEffectivelyEnabled);
                Assert.False(stop.IsEffectivelyVisible);
                Assert.DoesNotContain(card.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text?.Contains("private-marker", StringComparison.Ordinal) == true);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task FolderPickerFailureDoesNotReportAnInterruptedInspectionOrOverwriteANewerResult()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var initial = Report();
            var reader = new Reader();
            reader.Reply.SetResult(initial);
            await reader.CheckAsync().WaitAsync(TimeSpan.FromSeconds(30));
            var generation = reader.State.Generation;
            var card = new GameInspectionCard { DataContext = reader };
            var provider = Substitute.For<IStorageProvider>();
            var pending = new TaskCompletionSource<IReadOnlyList<IStorageFolder>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            provider.OpenFolderPickerAsync(Arg.Any<FolderPickerOpenOptions>()).Returns(_ => (++calls) switch
            {
                1 => Task.FromResult<IReadOnlyList<IStorageFolder>>([]),
                2 => Task.FromException<IReadOnlyList<IStorageFolder>>(new IOException("picker-marker")),
                3 => pending.Task,
                _ => throw new InvalidOperationException("Unexpected picker invocation"),
            });

            // Replace only this headless window's provider. Never open a system picker.
            var field = typeof(TopLevel).GetField("_storageProvider", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException(nameof(TopLevel), "_storageProvider");
            var window = new Window { Width = 820, Height = 720, Content = card };
            var saved = field.GetValue(window);
            try
            {
                field.SetValue(window, provider);
                window.Show();
                Frame(window);
                Assert.Same(provider, window.StorageProvider);
                var locate = Find<Button>(card, "Locate");
                var summary = Find<TextBlock>(card, "ResultSummary");
                var original = summary.Text;
                Assert.Contains(Status, original, StringComparison.Ordinal);

                locate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, calls);
                Assert.True(locate.IsEffectivelyEnabled);
                Assert.Equal(original, summary.Text);
                Assert.Equal(generation, reader.State.Generation);
                Assert.Same(initial, reader.State.Result);

                locate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, calls);
                Assert.True(locate.IsEffectivelyEnabled);
                Assert.NotEqual(UiText.InspectUnavailable, UiText.InspectFolderPickFailed);
                Assert.Equal(UiText.InspectFolderPickFailed, summary.Text);
                Assert.Equal(generation, reader.State.Generation);
                Assert.Same(initial, reader.State.Result);
                Assert.False(reader.State.Reading);
                Assert.Null(reader.State.Message);

                locate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(3, calls);
                Assert.False(locate.IsEffectivelyEnabled);
                var next = Report() with { Status = "Updated inspection" };
                reader.Reply = new TaskCompletionSource<GameInspection>(TaskCreationOptions.RunContinuationsAsynchronously);
                reader.Reply.SetResult(next);
                await reader.CheckAsync(Root, force: true).WaitAsync(TimeSpan.FromSeconds(30));
                await UntilAsync(() => summary.Text?.Contains(next.Status, StringComparison.Ordinal) == true);
                var updated = summary.Text;
                pending.SetException(new IOException("late-marker"));
                await UntilAsync(() => locate.IsEffectivelyEnabled);
                Frame(window);
                Assert.Equal(updated, summary.Text);
                Assert.Equal(generation + 1, reader.State.Generation);
                Assert.Same(next, reader.State.Result);
                Assert.Null(reader.State.Message);
                Assert.Equal(3, calls);
            }
            finally
            {
                pending.TrySetResult([]);
                field.SetValue(window, saved);
                window.Close();
            }
        });
    }

    [Fact]
    public async Task MissingVersionIsShownOnceAcrossCultures()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var saved = CultureInfo.CurrentUICulture;
            var window = new Window { Width = 820, Height = 720 };
            try
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ru-RU");
                var missing = Report() with
                {
                    Status = UiText.InspectNoStore,
                    Version = UiText.InspectNoVersion,
                    IsVersionMissing = true,
                };
                var reader = new Reader();
                reader.Reply.SetResult(missing);
                await reader.CheckAsync().WaitAsync(TimeSpan.FromSeconds(30));
                var card = new GameInspectionCard { DataContext = reader };
                window.Content = card;
                window.Show();
                Frame(window);
                var summary = Find<TextBlock>(card, "ResultSummary");
                Assert.Equal($"{missing.Status}  ·  {UiText.InspectNoVersion}", summary.Text);

                window.Content = null;
                Frame(window);
                Assert.True(string.IsNullOrEmpty(summary.Text));
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
                Assert.NotEqual(missing.Version, UiText.InspectNoVersion);
                window.Content = card;
                Frame(window);
                Assert.Same(missing, reader.State.Result);
                Assert.Equal($"{missing.Status}  ·  {UiText.InspectNoVersion}", summary.Text);

                var known = new Reader();
                known.Reply.SetResult(Report());
                await known.CheckAsync().WaitAsync(TimeSpan.FromSeconds(30));
                card.DataContext = known;
                Frame(window);
                Assert.Equal($"{Status}  ·  {UiText.Version} 1.2.3", summary.Text);

                var unselected = new Reader();
                unselected.Reply.SetResult(Report() with { Candidates = [], Selected = null });
                await unselected.CheckAsync().WaitAsync(TimeSpan.FromSeconds(30));
                card.DataContext = unselected;
                Frame(window);
                Assert.Equal(Status, summary.Text);
                card.DataContext = null;
                Frame(window);
                Assert.True(string.IsNullOrEmpty(summary.Text));
            }
            finally
            {
                CultureInfo.CurrentUICulture = saved;
                window.Close();
            }
        });
    }

    [Fact]
    public async Task FiftyVisibilityAndAttachmentChangesRetainTheCorrectSnapshotAtAllScales()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var reader = new Reader();
            reader.Reply.SetResult(Report());
            var card = new GameInspectionCard { DataContext = reader };
            var container = new ContentControl { Content = card };
            var scale = new LayoutTransformControl { Child = container };
            var window = new Window { Width = 1220, Height = 860, Content = scale };
            try
            {
                window.Show();
                Frame(window);
                await UntilAsync(() => reader.State.Result is not null &&
                    Find<TextBlock>(card, "ResultSummary").Text?.Contains(Status, StringComparison.Ordinal) == true);
                var revision = reader.State.Generation;
                int[] percents = [100, 125, 150, 200];
                for (var i = 0; i < 50; i++)
                {
                    window.RequestedThemeVariant = i % 8 < 4 ? ThemeVariant.Light : ThemeVariant.Dark;
                    var factor = percents[i % 4] / 100.0;
                    scale.LayoutTransform = new ScaleTransform(factor, factor);
                    if (i % 2 == 0) container.IsVisible = false;
                    else container.Content = null;
                    Frame(window);
                    Assert.False(card.IsEffectivelyVisible && card.IsAttachedToVisualTree());
                    Assert.True(string.IsNullOrEmpty(Find<TextBlock>(card, "ResultSummary").Text));
                    if (i % 2 == 0) container.IsVisible = true;
                    else container.Content = card;
                    Frame(window);
                    Assert.Equal(revision, reader.State.Generation);
                    Assert.Contains(Status, Find<TextBlock>(card, "ResultSummary").Text, StringComparison.Ordinal);
                    Assert.False(Find<TextBlock>(card, "ReadProgress").IsEffectivelyVisible);
                    Assert.Equal(Root, Find<SelectableTextBlock>(card, "SelectedRoot").Text);
                    var button = Find<Button>(card, "Locate");
                    Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Focusable);
                    Assert.Equal(UiText.LocateGameFolder, AutomationProperties.GetName(button));
                    var origin = button.TranslatePoint(default, window);
                    var end = button.TranslatePoint(new Point(button.Bounds.Width, button.Bounds.Height), window);
                    Assert.NotNull(origin);
                    Assert.NotNull(end);
                    Assert.InRange(origin.Value.X, 0, window.Bounds.Width);
                    Assert.InRange(end.Value.X, origin.Value.X + 1, window.Bounds.Width);
                    Assert.InRange(end.Value.Y, origin.Value.Y + 1, window.Bounds.Height);
                }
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

    private static void Frame(Window window)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);
}
