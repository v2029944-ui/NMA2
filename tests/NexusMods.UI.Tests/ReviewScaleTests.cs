using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ReviewScaleTests(AvaloniaApp app)
{
    // Scale the actual rendered control and its measure/arrange pass, keeping a fixed-size
    // host. This exercises effective space without changing the machine's DPI or theme.
    [Theory]
    [InlineData(100, false)]
    [InlineData(100, true)]
    [InlineData(125, false)]
    [InlineData(125, true)]
    [InlineData(150, false)]
    [InlineData(150, true)]
    [InlineData(200, false)]
    [InlineData(200, true)]
    public async Task DeletionRemainsReadableAndCancellableAtEveryScale(int scalePercent, bool light)
    {
        var scale = scalePercent / 100.0;
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var tool = new ModToolsView();
            tool.Connect(host.Window.ViewModel!, host.Window.ModTools);
            tool.Enter(new ModToolContext { Tool = ModTool.About }, null);
            var theme = light ? ThemeVariant.Light : ThemeVariant.Dark;
            var window = new Window
            {
                Width = 1240,
                Height = 720,
                RequestedThemeVariant = theme,
                Content = new LayoutTransformControl { LayoutTransform = new ScaleTransform(scale, scale), Child = tool },
            };
            try
            {
                window.Show();
                window.UpdateLayout();
                using var first = window.CaptureRenderedFrame();
                Assert.NotNull(first);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                Assert.True(tool.IsLoaded);
                Assert.Equal(theme, window.ActualThemeVariant);
                var x0 = tool.TranslatePoint(new Point(0, 0), window)!.Value.X;
                var x1 = tool.TranslatePoint(new Point(100, 0), window)!.Value.X;
                Assert.InRange(x1 - x0, scale * 100 - 0.5, scale * 100 + 0.5);

                var origin = Find<Button>(tool, "ExportReport");
                Assert.True(origin.Focus(NavigationMethod.Tab));
                var title = "Лунный свет 1.11.3 · " + string.Concat(Enumerable.Repeat("Старый файл в общей библиотеке ", 18));
                var details = string.Join(Environment.NewLine, Enumerable.Repeat(UiText.VDeleteDesc, 30));
                var acted = false;
                tool.Ask(title, details, UiText.Delete, (_, _) =>
                {
                    acted = true;
                    return Task.CompletedTask;
                });
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                var cancel = Find<Button>(tool, "ConfirmCancel");
                var confirm = Find<Button>(tool, "ConfirmButton");
                Assert.True(cancel.IsKeyboardFocusWithin);
                Assert.Contains(title, AutomationProperties.GetName(confirm)!);
                Assert.Equal(details, AutomationProperties.GetHelpText(confirm));
                var scroll = Find<ScrollViewer>(tool, "ConfirmationScroll");
                Assert.True(scroll.Viewport.Height > 0);
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                Assert.True(scroll.Focus(NavigationMethod.Tab));
                foreach (var action in new[] { cancel, confirm })
                {
                    Assert.True(action.Focus(NavigationMethod.Tab));
                    AssertVisible(action, window);
                }
                var caption = Assert.Single(confirm.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == UiText.Delete);
                AssertVisible(caption, window);
                Assert.Equal(TextTrimming.None, caption.TextTrimming);
                Assert.True(tool.HandleShortcut(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = confirm }));
                Assert.False(tool.DialogOpen);
                Assert.False(acted);
                Assert.True(origin.IsKeyboardFocusWithin);
            }
            finally
            {
                tool.Leave(closing: true);
                window.Close();
            }
        });
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);

    private static void AssertVisible(Control control, Window window)
    {
        Assert.True(control.IsEffectivelyVisible);
        var start = control.TranslatePoint(new Point(0, 0), window)!.Value;
        var end = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), window)!.Value;
        Assert.InRange(start.X, 0, window.Bounds.Width);
        Assert.InRange(start.Y, 0, window.Bounds.Height);
        Assert.InRange(end.X, start.X + 1, window.Bounds.Width);
        Assert.InRange(end.Y, start.Y + 1, window.Bounds.Height);
    }
}
