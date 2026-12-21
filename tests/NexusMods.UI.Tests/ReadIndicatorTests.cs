using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.Features.Updates;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ReadIndicatorTests(AvaloniaApp app)
{
    [Fact]
    public async Task QuickReadsAndDetachedIndicatorsCannotPaintLater()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var progress = new ProgressBar { IsVisible = false };
            var reveals = new List<bool>();
            var indicator = new ReadIndicator(progress, reveals.Add);
            var window = new Window { Content = progress, Width = 460, Height = 130 };
            try
            {
                window.Show();
                for (var i = 0; i < 4; i++)
                {
                    indicator.Update(true);
                    Assert.True(progress.IsEffectivelyVisible);
                    Assert.Equal(0, progress.Opacity);
                    indicator.Update(false);
                }
                indicator.Update(true);
                window.Content = null;
                await Task.Delay(320);
                Assert.DoesNotContain(true, reveals);
                window.Content = progress;
                Assert.Equal(0, progress.Opacity);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while (progress.Opacity == 0) await Task.Delay(10, timeout.Token);
                Frame(window);
                Assert.Equal(1, progress.Opacity);
                Assert.Single(reveals, visible => visible);
                indicator.Update(false);
                Assert.False(progress.IsEffectivelyVisible);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task ErrorsReplaceProgressImmediatelyAndSurviveItsDeadline()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var status = new GridReadStatus();
            var table = new ListBox();
            var count = new TextBlock();
            var grid = new Grid { Children = { table, count, status } };
            var window = new Window { Content = grid, Width = 480, Height = 180 };
            try
            {
                window.Show();
                var progress = status.FindControl<ProgressBar>("Progress")!;
                var failure = status.FindControl<TextBlock>("Failure")!;
                status.Update((false, false), table, count);
                Assert.Equal(0, progress.Opacity);
                Assert.False(table.IsEffectivelyVisible);
                Assert.False(count.IsEffectivelyVisible);
                status.Update((false, true), table, count);
                Frame(window);
                Assert.True(failure.IsEffectivelyVisible);
                Assert.Equal(1, failure.Opacity);
                await Task.Delay(320);
                Frame(window);
                Assert.True(failure.IsEffectivelyVisible);
                Assert.False(progress.IsEffectivelyVisible);
                Assert.False(table.IsEffectivelyVisible);
                status.Update((true, false), table, count);
                Assert.True(table.IsEffectivelyVisible);
                Assert.True(count.IsEffectivelyVisible);
                Assert.False(status.IsEffectivelyVisible);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task OpeningDoesNotResizeTheListAndSlowReadsRemainCancellable()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var window = host.Window;
            var tool = await OpenAsync(window, timeout.Token);
            var panel = Assert.IsType<VersionPanel>(tool.Versions);
            var body = tool.FindControl<ContentControl>("PageBody")!;
            var progress = tool.FindControl<Grid>("BusyPanel")!;
            var cancel = tool.FindControl<Button>("CancelButton")!;
            var add = panel.FindControl<Button>("AddVersionsButton")!;
            var height = body.Bounds.Height;
            Assert.True(height > 0);
            var result = new TaskCompletionSource<ModChoice[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            ControlReads(panel, () => result.Task);
            panel.Leave();
            panel.Refresh();
            try
            {
                window.UpdateLayout();
                Assert.Equal(Operation.ReadVersions, tool.Busy);
                Assert.True(progress.IsEffectivelyVisible);
                Assert.Equal(0, progress.Opacity);
                Assert.False(progress.IsHitTestVisible);
                Assert.False(cancel.IsEffectivelyVisible);
                Assert.False(add.IsEffectivelyEnabled);
                Assert.Equal(height, body.Bounds.Height);
                while (progress.Opacity == 0) await Task.Delay(10, timeout.Token);
                Frame(window);
                Assert.True(progress.IsHitTestVisible);
                Assert.True(cancel.IsEffectivelyVisible);
                Assert.True(cancel.Focus(NavigationMethod.Tab));
                Assert.False(add.IsEffectivelyEnabled);
                Assert.Equal(height, body.Bounds.Height);
                Assert.True(tool.HandleShortcut(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = cancel }));
                Assert.True(tool.CurrentToken!.Value.IsCancellationRequested);
                Assert.False(cancel.IsEnabled);
                result.SetResult([]);
                await IdleAsync(tool, timeout.Token);
                Frame(window);
                Assert.False(progress.IsVisible);
                Assert.Equal(UiText.Cancelled, tool.FindControl<TextBlock>("Notice")!.Text);
                Assert.True(add.IsEffectivelyEnabled);
            }
            finally
            {
                result.TrySetResult([]);
            }
        });
    }

    [Fact]
    public async Task ReturningBeforeAReadCompletesStartsAnIndependentRead()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var window = host.Window;
            var tool = await OpenAsync(window, timeout.Token);
            var panel = Assert.IsType<VersionPanel>(tool.Versions);
            var old = new TaskCompletionSource<ModChoice[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            ControlReads(panel, () =>
            {
                if (Interlocked.Increment(ref calls) > 1) return Task.FromResult(Array.Empty<ModChoice>());
                started.SetResult();
                return old.Task;
            });
            panel.Leave();
            panel.Refresh();
            try
            {
                await started.Task.WaitAsync(timeout.Token);
                var previous = tool.CurrentToken!.Value;
                tool.Leave();
                Assert.True(previous.IsCancellationRequested);
                tool.Enter(new ModToolContext { Tool = ModTool.Versions }, null);
                await IdleAsync(tool, timeout.Token);
                Frame(window);
                Assert.Equal(2, calls);
                var empty = panel.FindControl<StackPanel>("VersionEmpty")!;
                Assert.True(empty.IsEffectivelyVisible);
                old.SetResult([]);
                await Task.Delay(320, timeout.Token);
                Frame(window);
                Assert.True(empty.IsEffectivelyVisible);
                Assert.Equal(Operation.None, tool.Busy);
                Assert.False(tool.FindControl<Grid>("BusyPanel")!.IsVisible);
                Assert.False(tool.FindControl<Border>("NoticePanel")!.IsVisible);
            }
            finally
            {
                old.TrySetResult([]);
            }
        });
    }

    private static async Task<ModToolsView> OpenAsync(NexusMods.App.UI.Windows.MainWindow window, CancellationToken token)
    {
        window.OpenTool(ModTool.Versions);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var tool = Assert.IsType<ModToolsView>(window.ActiveTool);
        await IdleAsync(tool, token);
        Frame(window);
        return tool;
    }

    private static void ControlReads(VersionPanel panel, Func<Task<ModChoice[]>> read)
    {
        var catalog = Substitute.For<IUpdateCatalog>();
        catalog.Pending().Returns(Array.Empty<PendingBatch>());
        catalog.ReadAsync(Arg.Any<LoadoutId?>(), Arg.Any<CancellationToken>()).Returns(_ => read());
        var property = typeof(ArchiveInputPanel).GetProperty("Catalog", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(property);
        property.SetValue(panel, catalog);
    }

    private static async Task IdleAsync(ModToolsView tool, CancellationToken token)
    {
        while (tool.Busy != Operation.None) await Task.Delay(10, token);
    }

    private static void Frame(Window window)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }
}
