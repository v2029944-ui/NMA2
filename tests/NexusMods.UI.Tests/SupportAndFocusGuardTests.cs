using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.Abstractions.Logging;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class SupportAndFocusGuardTests(AvaloniaApp app)
{
    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), c => c.Name == name);

    private sealed class Interrupted : MemoryStream
    {
        public override void CopyTo(Stream destination, int bufferSize)
        {
            destination.WriteByte(7);
            throw new IOException("Interrupted");
        }

        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            await destination.WriteAsync(new byte[] { 8, 7 }, cancellationToken);
            throw new IOException("Interrupted");
        }
    }

    [Fact]
    public void InterruptedLocalExportKeepsThePreviousFileAndCleansUp()
    {
        var folder = Directory.CreateTempSubdirectory("nma2-local-report-");
        var path = Path.Combine(folder.FullName, "report.zip");
        try
        {
            byte[] previous = [1, 2, 3, 4, 5];
            File.WriteAllBytes(path, previous);
            using var bad = new Interrupted();
            Assert.Throws<IOException>(() => SupportActions.SaveLocal(path, bad));
            Assert.Equal(previous, File.ReadAllBytes(path));
            Assert.Equal(path, Assert.Single(Directory.EnumerateFiles(folder.FullName)));
            using var good = new MemoryStream([9, 8]);
            SupportActions.SaveLocal(path, good);
            Assert.Equal(new byte[] { 9, 8 }, File.ReadAllBytes(path));
            Assert.Equal(path, Assert.Single(Directory.EnumerateFiles(folder.FullName)));
        }
        finally
        {
            File.Delete(path);
            folder.Delete();
        }
    }

    [Fact]
    public async Task PartialProviderWriteRollsBackAndUnsupportedStreamRemainsUntouched()
    {
        byte[] previous = [1, 2, 3, 4, 5];
        using var output = new MemoryStream(previous.ToArray());
        using var bad = new Interrupted();
        await Assert.ThrowsAsync<IOException>(() => SupportActions.SaveStreamAsync(output, bad));
        Assert.Equal(previous, output.ToArray());
        using var large = new MemoryStream();
        large.SetLength(4 * 1024 * 1024 + 1);
        using var good = new MemoryStream([8]);
        await Assert.ThrowsAsync<IOException>(() => SupportActions.SaveStreamAsync(large, good));
        Assert.Equal(4 * 1024 * 1024 + 1, large.Length);
        Assert.Equal(0, good.Position);
    }

    [Fact]
    public async Task MissingDriverDoesNotCreateAnEmptyOptionOrSkipProfileFocus()
    {
        var report = SupportBundle.Capture(new Version(1, 2), [], [("Skyrim", 1, 0)], null, null, null);
        Assert.False(report.HasDrivers);
        Assert.DoesNotContain("GPU driver", report.Summary(new SupportSections()));
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var dialog = new SupportReviewWindow(report, false);
            var result = dialog.ShowDialog<SupportSections?>(host.Window);
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var box = Assert.Single(dialog.GetVisualDescendants().OfType<CheckBox>(), c => c.IsEffectivelyVisible);
                Assert.Equal(UiText.ReviewUiProfiles, AutomationProperties.GetName(box));
                Assert.True(box.IsKeyboardFocusWithin);
            }
            finally
            {
                dialog.Close();
            }
            Assert.Null(await result.WaitAsync(TimeSpan.FromSeconds(5)));
        });
    }

    [Fact]
    public async Task EmptyNameAndSecondRequestCannotReplaceThePendingConfirmation()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            window.OpenTool(ModTool.About);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var tool = Assert.IsType<ModToolsView>(window.ActiveTool);
            var acted = false;
            tool.Ask("First", "One", UiText.Save, (_, _) => { acted = true; return Task.CompletedTask; }, "   ");
            tool.Ask("Second", "Two", UiText.Delete, (_, _) => { acted = true; return Task.CompletedTask; });
            window.UpdateLayout();
            var confirm = Find<Button>(tool, "ConfirmButton");
            Assert.Contains("First", AutomationProperties.GetName(confirm)!);
            confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(tool.DialogOpen);
            var name = Find<TextBox>(tool, "ConfirmName");
            Assert.Equal("", name.Text);
            Assert.Equal(UiText.NameRequired, AutomationProperties.GetHelpText(name));
            Assert.True(name.IsKeyboardFocusWithin);
            var escape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            name.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.False(tool.DialogOpen);
            Assert.False(acted);
        });
    }

    [Fact]
    public async Task ReorderedRowsKeepTheNeighbourAndControlEnterOnlyOpensReview()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            window.OpenTool(ModTool.Versions);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var tool = Assert.IsType<ModToolsView>(window.ActiveTool);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (tool.Busy != Operation.None) await Task.Delay(20, timeout.Token);
            var art = ModArtwork.For(tool.Services);
            VersionRow Row(uint id)
            {
                var use = new ModUse(LoadoutId.From(EntityId.From(99)), default, "Profile", LoadoutKind.Default,
                    false, default, EntityId.From(id));
                var file = new ModRelease(LibraryItemId.From(EntityId.From(id)), $"demo-{id}.zip", 200,
                    DateTimeOffset.UnixEpoch, new ModDetails($"Demo {id}", "variant", "1.0"), [use], false, null, null);
                var next = file with
                {
                    Id = LibraryItemId.From(EntityId.From(100 + id)),
                    Uses = [],
                    Info = new ModDetails($"Demo {id}", "variant", "2.0")
                };
                return new VersionRow(new ModChoice(file, next, null), tool.Selected?.Id, art, false, new CancellationToken(true));
            }

            VersionRow[] previous = [Row(11), Row(12), Row(13), Row(14)];
            VersionRow[] current = [Row(13), Row(14), Row(11)];
            Assert.Same(current[0], VersionPanel.SurvivingNeighbour(previous, 1, current));
            Assert.Same(current[2], VersionPanel.SurvivingNeighbour(previous, 1, [current[2]]));
            Assert.Null(VersionPanel.SurvivingNeighbour(previous, 1, []));
            var list = Find<ListBox>(tool, "VersionList");
            list.ItemsSource = current;
            list.SelectedItem = current[0];
            window.UpdateLayout();
            var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = KeyModifiers.Control };
            list.RaiseEvent(key);
            Assert.True(key.Handled);
            Assert.True(tool.DialogOpen);
            var cancel = Find<Button>(tool, "ConfirmCancel");
            cancel.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.False(tool.DialogOpen);
            Assert.Same(current[0], list.SelectedItem);
        });
    }
}
