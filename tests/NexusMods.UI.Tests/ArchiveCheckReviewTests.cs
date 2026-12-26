using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.Abstractions.Logging;
using NexusMods.App.UI.Windows;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ArchiveCheckReviewTests
{
    public ArchiveCheckReviewTests(AvaloniaApp app) => ArgumentNullException.ThrowIfNull(app);

    [Fact]
    public async Task BothDialogsOfferAnIndependentChoiceAndCopyUsesOnlyTheReviewedSummary()
    {
        using var capture = new ArchiveCheckTestLog();
        var operation = Guid.NewGuid();
        capture.Diagnostics.Record(operation, ArchiveCheckOutcome.InvalidPath, 3, 861, TimeSpan.FromMilliseconds(25));
        var report = SupportBundle.Capture(new Version(1, 2), [], [], null, null, null, capture.Diagnostics);
        var code = $"RE_PATH_UNSAFE operation {operation:D} elapsedMs 25 entries 3 bytes 861";
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var owner = new Window { Width = 500, Height = 400 };
            owner.Show();
            try
            {
                var clipboard = owner.Clipboard;
                Assert.NotNull(clipboard);
                // Check isolation before any read or write, including in a misconfigured runner.
                var impl = clipboard.GetType().GetField("_clipboardImpl", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(clipboard);
                Assert.NotNull(impl);
                Assert.Same(typeof(AvaloniaHeadlessPlatformOptions).Assembly, impl.GetType().Assembly);
                Assert.Equal("Avalonia.Headless.HeadlessClipboardImplStub", impl.GetType().FullName);
                foreach (var export in new[] { false, true })
                {
                    foreach (var include in new[] { true, false })
                    {
                        var selected = await ReviewAsync(owner, report, export, include, code);
                        Assert.Equal(include, selected.ArchiveCheck);
                        Assert.False(selected.Events);
                        Assert.False(selected.Build);
                        if (export) continue;
                        await SupportActions.CopyAsync(owner, report, selected);
                        var text = await clipboard.TryGetTextAsync();
                        Assert.NotNull(text);
                        Assert.Equal(report.Summary(selected), text);
                        if (include) Assert.Contains(code, text);
                        else Assert.DoesNotContain(operation.ToString("D"), text);
                    }
                }
            }
            finally
            {
                owner.Close();
            }
        });
    }

    private static async Task<SupportSections> ReviewAsync(Window owner, SupportReport report, bool export, bool include, string code)
    {
        var dialog = new SupportReviewWindow(report, export);
        var result = dialog.ShowDialog<SupportSections?>(owner);
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var controls = dialog.GetVisualDescendants().ToArray();
            var preview = Assert.Single(controls.OfType<TextBox>(), item => item.Name == "Preview");
            var toggle = Assert.Single(controls.OfType<CheckBox>(), item => item.IsEffectivelyVisible);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(toggle)));
            Assert.True(toggle.Focus(NavigationMethod.Tab));
            Assert.True(toggle.IsChecked);
            Assert.Contains(code, preview.Text!);
            toggle.IsChecked = false;
            Assert.DoesNotContain(code, preview.Text!);
            Assert.DoesNotContain("ArchiveCheck", preview.Text!);
            Assert.False(result.IsCompleted);
            if (include)
            {
                toggle.IsChecked = true;
                Assert.Contains(code, preview.Text!);
            }
            var label = export ? UiText.Save : UiText.Copy;
            var confirm = Assert.Single(controls.OfType<Button>(), button => Equals(button.Content, label));
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var selected = await result.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(selected);
            return selected;
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
        }
    }
}
