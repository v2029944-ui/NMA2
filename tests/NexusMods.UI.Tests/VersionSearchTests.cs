using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class VersionSearchTests(AvaloniaApp app)
{
    private async Task WithVersionsAsync(Func<ModToolsView, VersionPanel, TextBox, ListBox, Task> check)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            window.OpenTool(ModTool.Versions);
            await SettleAsync();
            var tool = Assert.IsType<ModToolsView>(window.ActiveTool);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (tool.Busy != Operation.None) await Task.Delay(20, timeout.Token);
            window.UpdateLayout();
            var panel = Assert.IsType<VersionPanel>(tool.Versions);
            var art = ModArtwork.For(tool.Services);

            VersionRow Row(uint id, string name, string archive, string current, string target, bool installed = false, bool pinned = false)
            {
                var use = new ModUse(LoadoutId.From(EntityId.From(99)), default, "Profile", LoadoutKind.Default,
                    false, default, EntityId.From(id));
                var file = new ModRelease(LibraryItemId.From(EntityId.From(id)), archive, 200, DateTimeOffset.UnixEpoch,
                    new ModDetails(name, name, current), installed ? [use] : [], false, null, null)
                { Pinned = pinned };
                var next = file with
                {
                    Id = LibraryItemId.From(EntityId.From(id + 1000)),
                    FileName = $"target-{id}.zip",
                    Info = new ModDetails(name, name, target),
                    Uses = [],
                };
                return new VersionRow(new ModChoice(file, next, null), tool.Selected?.Id, art, false, new CancellationToken(true));
            }

            VersionRow[] rows =
            [
                Row(1, "TweakXL", "core.zip", "1.11.3", "1.11.4", installed: true),
                Row(2, "TweakXL Bridge", "addon.zip", "1.11.4", "1.12.0", installed: true),
                Row(3, "TweakXL", "old-blue.zip", "1.11.4", "1.12.0"),
                Row(4, "TweakXL", "old-red.zip", "1.11.4", "1.12.0"),
                Row(5, "TweakXL", "pinned.zip", "1.11.4", "1.12.0", pinned: true),
                Row(6, "Other", "unrelated.zip", "1.11.4", "9.1", installed: true),
                Row(7, "TweakXL", "different.zip", "8.0", "8.1", installed: true),
                Row(8, "Other", "spare.zip", "1.11.4", "9.1"),
            ];
            var source = typeof(VersionPanel).GetField("_versions", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(source);
            source.SetValue(panel, rows);
            await check(tool, panel, panel.FindControl<TextBox>("VersionSearch")!, panel.FindControl<ListBox>("VersionList")!);
        });
    }

    private static async Task SettleAsync() =>
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Click(Control root, string name) =>
        root.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Expect(ListBox table, params string[] files) =>
        Assert.Equal(files, table.Items.Cast<VersionRow>().Select(row => row.File));

    [Fact]
    public Task WordsMustMatchTheSameRowAcrossAllFourColumns() =>
        WithVersionsAsync(async (_, _, search, table) =>
        {
            search.Text = "  1.11.4   TWEAKxl\tCORE.ZIP  1.11.3  ";
            await SettleAsync();
            Expect(table, "core.zip");

            search.Text = "bridge\u00a01.11.4";
            await SettleAsync();
            Expect(table, "addon.zip");

            search.Text = "tweakxl 9.1";
            await SettleAsync();
            Expect(table);

            search.Text = "BLUE.ZIP";
            await SettleAsync();
            Expect(table, "old-blue.zip");

            search.Text = "   ";
            await SettleAsync();
            Assert.Equal(8, table.ItemCount);
        });

    [Fact]
    public Task CountersAndCategoryFiltersUseOnlyTheMatches() =>
        WithVersionsAsync(async (_, panel, search, table) =>
        {
            search.Text = "TweakXL 1.11.4";
            await SettleAsync();
            Expect(table, "core.zip", "addon.zip", "old-blue.zip", "old-red.zip", "pinned.zip");
            Assert.Equal(UiMessage.Format(UiText.VCount, 5), panel.FindControl<Button>("VAll")!.Content);
            Assert.Equal($"{UiText.VFound} 2", panel.FindControl<Button>("VUpdates")!.Content);
            Assert.Equal($"{UiText.VOld} 2", panel.FindControl<Button>("VOlder")!.Content);
            Assert.Equal("1", panel.FindControl<TextBlock>("PinnedCount")!.Text);
            Assert.True(panel.FindControl<Button>("VPinned")!.IsVisible);

            Click(panel, "VUpdates");
            Expect(table, "core.zip", "addon.zip");
            Assert.True(panel.FindControl<Button>("UpdateAllButton")!.IsVisible);
            Assert.False(panel.FindControl<Button>("CleanVersionsButton")!.IsVisible);

            Click(panel, "VOlder");
            Expect(table, "old-blue.zip", "old-red.zip");
            Assert.True(panel.FindControl<Button>("CleanVersionsButton")!.IsVisible);
            Assert.False(panel.FindControl<Button>("UpdateAllButton")!.IsVisible);

            Click(panel, "VPinned");
            Expect(table, "pinned.zip");
            Click(panel, "VAll");
            Expect(table, "core.zip", "addon.zip", "old-blue.zip", "old-red.zip", "pinned.zip");
        });

    [Fact]
    public Task BatchAndCleanupReviewTheLatestSearchBeforeTextChangedRuns() =>
        WithVersionsAsync(async (tool, panel, search, table) =>
        {
            search.Text = ".zip";
            await SettleAsync();
            Assert.Equal(8, table.ItemCount);
            search.Text = "TweakXL 1.11.4";
            Click(panel, "UpdateAllButton");
            Assert.True(tool.DialogOpen);
            var update = tool.FindControl<TextBlock>("ConfirmInfo")!.Text!;
            Assert.Contains("target-1.zip", update);
            Assert.Contains("target-2.zip", update);
            foreach (var excluded in new[] { 3, 4, 5, 6, 7, 8 })
                Assert.DoesNotContain($"target-{excluded}.zip", update);
            Click(tool, "ConfirmCancel");
            Assert.False(tool.DialogOpen);

            search.Text = ".zip";
            await SettleAsync();
            Assert.Equal(8, table.ItemCount);
            search.Text = "TweakXL 1.11.4";
            Click(panel, "CleanVersionsButton");
            Assert.True(tool.DialogOpen);
            var cleanup = tool.FindControl<TextBlock>("ConfirmInfo")!.Text!;
            Assert.Contains("old-blue.zip", cleanup);
            Assert.Contains("old-red.zip", cleanup);
            Assert.DoesNotContain("spare.zip", cleanup);
            Assert.DoesNotContain("pinned.zip", cleanup);
            Assert.DoesNotContain("core.zip", cleanup);
            Assert.DoesNotContain("addon.zip", cleanup);
            Click(tool, "ConfirmCancel");
            Assert.False(tool.DialogOpen);
        });
}
