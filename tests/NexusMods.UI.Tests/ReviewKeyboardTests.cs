using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ReviewKeyboardTests(AvaloniaApp app)
{
    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), c => c.Name == name);

    [Fact]
    public async Task LongConfirmationKeepsActionsReachableAndEscapeReturnsToSender()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            window.Width = 940;
            window.Height = 620;
            window.OpenTool(ModTool.About);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var tool = Assert.IsType<ModToolsView>(window.ActiveTool);
            var origin = Find<Button>(tool, "ExportReport");
            Assert.True(origin.Focus(NavigationMethod.Tab));
            var title = string.Concat(Enumerable.Repeat("Длинное имя файла и расширения с пробелами ", 16));
            var description = string.Join(Environment.NewLine, Enumerable.Repeat(UiText.VDeleteDesc, 35));
            var acted = false;
            tool.Ask(title, description, UiText.Delete, (_, _) =>
            {
                acted = true;
                return Task.CompletedTask;
            });
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var confirm = Find<Button>(tool, "ConfirmButton");
            var cancel = Find<Button>(tool, "ConfirmCancel");
            var scroll = Find<ScrollViewer>(tool, "ConfirmationScroll");
            Assert.True(cancel.IsKeyboardFocusWithin);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.True(scroll.Focus(NavigationMethod.Tab));
            Assert.Contains(title, AutomationProperties.GetName(confirm)!);
            Assert.Equal(description, AutomationProperties.GetHelpText(confirm));
            foreach (var button in new[] { cancel, confirm })
            {
                Assert.True(button.Focus(NavigationMethod.Tab));
                var bottom = button.TranslatePoint(new Point(button.Bounds.Width, button.Bounds.Height), window)!.Value;
                Assert.InRange(bottom.X, 1, window.Bounds.Width);
                Assert.InRange(bottom.Y, 1, window.Bounds.Height);
            }
            Assert.True(tool.HandleShortcut(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = confirm }));
            Assert.False(tool.DialogOpen);
            Assert.False(acted);
            Assert.True(origin.IsKeyboardFocusWithin);
        });
    }

    [Fact]
    public async Task DeleteReviewsOnlyTheSelectedVersionAndCannotActOnAnOpenDialog()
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
            window.UpdateLayout();
            var panel = Assert.IsType<VersionPanel>(tool.Versions);
            var table = Find<ListBox>(tool, "VersionList");
            var art = ModArtwork.For(tool.Services);
            VersionRow MakeRow(uint id)
            {
                var file = new ModRelease(LibraryItemId.From(EntityId.From(id)), $"Sample-{id}.zip", 210,
                    DateTimeOffset.UnixEpoch, new ModDetails($"Sample {id}", "sample", "1.0"), [], false, null, null);
                var next = file with { Id = LibraryItemId.From(EntityId.From(id + 1000)), Info = new ModDetails($"Sample {id}", "sample", "1.1") };
                return new VersionRow(new ModChoice(file, next, null), tool.Selected?.Id, art, false, new CancellationToken(true));
            }

            var rows = Enumerable.Range(1, 125).Select(i => MakeRow((uint)i)).ToArray();
            table.ItemsSource = rows.Reverse().ToArray();
            table.SelectedItem = rows[14];
            window.UpdateLayout();
            panel.FocusCurrentVersion();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            Assert.True(table.IsKeyboardFocusWithin);
            var item = Assert.IsType<ListBoxItem>(table.ContainerFromItem(rows[14]));
            Assert.Equal(rows[14].AccessibleLabel, AutomationProperties.GetName(item));
            Assert.Contains("Sample 15", AutomationProperties.GetName(Find<Button>(item, "DeleteVersionButton"))!);
            Assert.Equal(UiText.ReviewUiVersionKeys, AutomationProperties.GetHelpText(table));
            var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete, Source = item };
            Assert.True(tool.HandleShortcut(key));
            Assert.True(tool.DialogOpen);
            Assert.False(tool.HandleShortcut(key));
            var confirm = Find<Button>(tool, "ConfirmButton");
            Assert.Contains("Sample 15", AutomationProperties.GetName(confirm)!);
            Assert.Contains("1.0", AutomationProperties.GetName(confirm)!);
            Assert.Contains(UiText.VDeleteDesc, AutomationProperties.GetHelpText(confirm)!);
            Assert.True(tool.HandleShortcut(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = confirm }));
            Assert.Same(rows[14], table.SelectedItem);
            Assert.True(table.IsKeyboardFocusWithin);
        });
    }
}
