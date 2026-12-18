using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class KeyboardHelpTests(AvaloniaApp app)
{
    [Fact]
    public async Task NarrowAboutPageExplainsPreviewAndOpensArchiveCheckFromKeyboard()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            window.Width = 940;
            window.Height = 660;
            window.OpenTool(ModTool.About);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            var tool = Assert.IsType<ModToolsView>(window.ActiveTool);
            var about = Assert.Single(tool.GetVisualDescendants().OfType<AboutPanel>());
            var text = about.GetVisualDescendants().OfType<TextBlock>()
                .Where(block => block.IsEffectivelyVisible).ToArray();
            foreach (var hint in new[] { UiText.ShortcutArchives, UiText.ShortcutHint, UiText.ShortcutPreview })
            {
                var block = Assert.Single(text, candidate => candidate.Text == hint);
                Assert.Equal(TextWrapping.Wrap, block.TextWrapping);
                Assert.InRange(block.Bounds.Width, 1, about.Bounds.Width);
                var card = block.GetVisualAncestors().OfType<Border>().First(border => border.Classes.Contains("card"));
                var label = Assert.IsAssignableFrom<ISolidColorBrush>(block.Foreground);
                var background = Assert.IsAssignableFrom<ISolidColorBrush>(card.Background);
                Assert.Equal(byte.MaxValue, label.Color.A);
                Assert.Equal(byte.MaxValue, background.Color.A);
                Assert.True((Luminance(label.Color) + 0.05) / (Luminance(background.Color) + 0.05) >= 4.5);
            }

            window.KeyPressQwerty(PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Shift);
            window.KeyReleaseQwerty(PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Shift);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var scan = Assert.IsType<ModToolsView>(window.ActiveTool);
            var picker = Assert.IsType<Button>(scan.FindControl<Button>("SelectArchives"));
            Assert.True(picker.IsEffectivelyVisible);
            Assert.True(picker.Focus(NavigationMethod.Tab));
            Assert.True(picker.IsKeyboardFocusWithin);
        });
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte value)
        {
            var channel = value / 255d;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
    }
}
