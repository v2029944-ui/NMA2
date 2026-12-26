using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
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
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewVersionRowTests(AvaloniaApp app)
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void Click(Control root, string name) =>
        root.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task OpenDetailsAsync(VersionPanel panel, VersionRow row)
    {
        var open = typeof(VersionPanel).GetMethod("OpenModDetails", PrivateInstance);
        Assert.NotNull(open);
        open.Invoke(panel, [new Button { DataContext = row }, new RoutedEventArgs(Button.ClickEvent)]);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Same(row, panel.FindControl<Border>("DetailHeader")!.DataContext);
    }

    private static IUpdateCatalog ReplaceCatalog(VersionPanel panel)
    {
        var catalog = Substitute.For<IUpdateCatalog>();
        var property = typeof(ArchiveInputPanel).GetProperty("Catalog", PrivateInstance);
        Assert.NotNull(property);
        property.SetValue(panel, catalog);
        return catalog;
    }

    private async Task WithRowsAsync(Func<ModToolsView, VersionPanel, VersionRow[], Task> check)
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
            var panel = Assert.IsType<VersionPanel>(tool.Versions);
            var profile = tool.Selected?.Id;
            var art = ModArtwork.For(tool.Services);
            VersionRow Row(uint id, bool installed, bool readOnly = false, bool blockedTarget = false)
            {
                var name = $"Example {id}";
                var use = new ModUse(profile ?? LoadoutId.From(EntityId.From(99)), default, "Visible profile",
                    LoadoutKind.Default, false, default, EntityId.From(id));
                var file = new ModRelease(LibraryItemId.From(EntityId.From(id)), $"source-{id}.zip", 200,
                    DateTimeOffset.UnixEpoch, new ModDetails(name, name, "1.0"), installed ? [use] : [], false, null, null)
                { IsReadOnly = readOnly };
                var next = file with
                {
                    Id = LibraryItemId.From(EntityId.From(id + 1000)),
                    FileName = $"target-{id}.zip",
                    Info = new ModDetails(name, name, "2.0"),
                    Uses = [],
                    IsReadOnly = blockedTarget,
                };
                return new VersionRow(new ModChoice(file, next, null), profile, art, false, new CancellationToken(true));
            }

            VersionRow[] rows =
            [
                Row(31, true, readOnly: true), Row(32, true), Row(33, true),
                Row(34, false, readOnly: true), Row(35, false), Row(36, false),
                Row(37, true, blockedTarget: true), Row(38, false, blockedTarget: true),
            ];
            var source = typeof(VersionPanel).GetField("_versions", PrivateInstance);
            Assert.NotNull(source);
            source.SetValue(panel, rows);
            panel.FindControl<TextBox>("VersionSearch")!.Text = ".zip";
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            Assert.Equal(rows.Length, panel.FindControl<ListBox>("VersionList")!.ItemCount);
            await check(tool, panel, rows);
        });
    }

    [Fact]
    public Task MixedSelectionKeepsUsesButExcludesProtectedSourcesAndTargets() =>
        WithRowsAsync((tool, panel, rows) =>
        {
            var blocked = rows[0];
            Assert.True(blocked.IsReadOnly);
            Assert.True(blocked.Locked);
            Assert.False(blocked.CanChooseFile);
            Assert.False(blocked.HasUpdate);
            Assert.Equal(UiText.ReadOnly, blocked.Status);
            Assert.Contains(UiText.GameChangesUnavailable, blocked.AccessibleLabel);
            Assert.Contains(UiText.GameChangesUnavailable, blocked.Description);
            Assert.Contains("Visible profile", blocked.Usage);
            Assert.False(rows[3].CanRemove);
            Assert.False(rows[6].HasUpdate);
            Assert.False(rows[7].CanRemove);
            Assert.DoesNotContain(UiText.GameChangesUnavailable, rows[1].AccessibleLabel);
            Assert.Equal($"{UiText.VFound} 2", panel.FindControl<Button>("VUpdates")!.Content);
            Assert.Equal($"{UiText.VOld} 2", panel.FindControl<Button>("VOlder")!.Content);

            Click(panel, "UpdateAllButton");
            Assert.True(tool.DialogOpen);
            var update = tool.FindControl<TextBlock>("ConfirmInfo")!.Text!;
            Assert.Contains("target-32.zip", update);
            Assert.Contains("target-33.zip", update);
            Assert.DoesNotContain("target-31.zip", update);
            Assert.DoesNotContain("target-37.zip", update);
            Click(tool, "ConfirmCancel");

            Click(panel, "CleanVersionsButton");
            Assert.True(tool.DialogOpen);
            var cleanup = tool.FindControl<TextBlock>("ConfirmInfo")!.Text!;
            Assert.Contains("source-35.zip", cleanup);
            Assert.Contains("source-36.zip", cleanup);
            Assert.DoesNotContain("source-34.zip", cleanup);
            Assert.DoesNotContain("source-38.zip", cleanup);
            Click(tool, "ConfirmCancel");
            return Task.CompletedTask;
        });

    [Fact]
    public Task ProtectedDetailsRejectPinAndEitherEndOfARuleWithoutHidingTheRule() =>
        WithRowsAsync(async (tool, panel, rows) =>
        {
            var catalog = ReplaceCatalog(panel);
            var link = new ModRelation(Guid.NewGuid(), 31, 32, "Primary", "Partner", RelationKind.Dependency, FollowRule.Wait, "");
            var reverse = link with { Id = Guid.NewGuid(), Primary = 32, Partner = 31 };
            catalog.Relations().Returns(new[] { link, reverse });
            foreach (var row in rows.Take(2))
            {
                await OpenDetailsAsync(panel, row);
                var reason = panel.FindControl<TextBlock>("DetailReadOnlyReason")!;
                Assert.Equal(row.IsReadOnly, reason.IsVisible);
                Assert.Equal(UiText.GameChangesUnavailable, reason.Text);
                Assert.Equal(!row.IsReadOnly, panel.FindControl<Button>("PinButton")!.IsVisible);
                if (row.IsReadOnly)
                {
                    Assert.False(panel.FindControl<StackPanel>("PageForm")!.IsVisible);
                    Assert.False(panel.FindControl<StackPanel>("LinksForm")!.IsVisible);
                    Click(panel, "PinButton");
                }
                var links = panel.FindControl<StackPanel>("LinkedList")!;
                Assert.True(links.IsVisible);
                Assert.Equal(2, links.Children.Count);
                foreach (var border in links.Children.Cast<Border>())
                {
                    var remove = Assert.Single(Assert.IsType<StackPanel>(border.Child).Children.OfType<Button>());
                    Assert.False(remove.IsVisible);
                    remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                Assert.False(tool.DialogOpen);
                Click(panel, "BackToVersionsButton");
            }
            await catalog.DidNotReceive().PinAsync(rows[0].Choice.File, true);
            await catalog.DidNotReceive().UnlinkAsync(link);
            await catalog.DidNotReceive().UnlinkAsync(reverse);
        });

    [Fact]
    public Task PersonalCoverCanBeViewedButCannotBeReplacedOrReset() =>
        WithRowsAsync(async (tool, panel, rows) =>
        {
            var folder = Directory.CreateTempSubdirectory("nma2-preview-row-");
            try
            {
                var art = new ModArtwork(tool.Services, folder.FullName);
                var field = typeof(VersionPanel).GetField("_artwork", PrivateInstance);
                Assert.NotNull(field);
                field.SetValue(panel, art);
                using var source = new MemoryStream(VersionArt.FullCover(2));
                await art.SaveAsync(rows[0].Choice.File.Info, source, CancellationToken.None);
                var path = Assert.Single(folder.GetFiles("*.png")).FullName;
                var before = await File.ReadAllBytesAsync(path);

                await OpenDetailsAsync(panel, rows[0]);
                Click(panel, "DetailPreviewButton");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                while (panel.FindControl<Image>("PreviewFull")!.Source == null) await Task.Delay(20, timeout.Token);
                Assert.True(panel.PreviewOpen);
                Assert.True(panel.FindControl<TextBlock>("PreviewReadOnlyReason")!.IsVisible);
                foreach (var button in new[] { "SetCoverButton", "ResetCoverButton", "ChooseCoverButton", "ChooseEmptyCover", "BindPreviewButton" })
                    Assert.False(panel.FindControl<Button>(button)!.IsVisible);

                Click(panel, "ResetCoverButton");
                Click(panel, "SetCoverButton");
                Assert.True(panel.PreviewOpen);
                Assert.False(tool.FindControl<Border>("ConfirmPanel")!.IsVisible);
                Assert.Equal(before, await File.ReadAllBytesAsync(path));
                Click(panel, "ClosePreviewButton");
                Assert.False(panel.PreviewOpen);
                Assert.False(tool.DialogOpen);
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        });

    [Fact]
    public Task HistoryAndQueueRemainReadableWithoutResumingOrUndoingAProtectedPair() =>
        WithRowsAsync((_, panel, _) =>
        {
            var catalog = ReplaceCatalog(panel);
            var site = new InstallSite(99, "Visible profile", 1, 2);
            var change = new VersionChange(32, 31, "Example", "1.0", "2.0", [site]);
            var history = new UpdateHistory(Guid.NewGuid(), DateTimeOffset.UnixEpoch, 0, [change], null, []);
            var ordinary = history with { Id = Guid.NewGuid(), Changes = [change with { To = 33 }] };
            catalog.History().Returns(new[] { history, ordinary });
            catalog.CanUndo(Arg.Any<UpdateHistory>()).Returns(true);
            var pending = new PendingItem(31, "Example", "1.0", "2.0", 32, null, [site]);
            var queue = new PendingBatch(Guid.NewGuid(), DateTimeOffset.UnixEpoch, null, null, [pending], false, false, false, false, []);
            var other = queue with { Id = Guid.NewGuid(), Items = [pending with { Source = 33 }] };
            catalog.Pending().Returns(new[] { queue, other });
            var list = panel.FindControl<ListBox>("ActivityList")!;
            foreach (var button in new[] { "HistoryButton", "ToolsQueueButton" })
            {
                Click(panel, button);
                var activity = list.Items.Cast<UpdateActivity>().ToArray();
                Assert.Equal(2, activity.Length);
                Assert.False(activity[0].CanAct);
                Assert.Equal(UiText.GameChangesUnavailable, activity[0].Status);
                Assert.Contains("Visible profile", activity[0].Profiles);
                Assert.True(activity[1].CanAct);
            }
            return Task.CompletedTask;
        });
}
