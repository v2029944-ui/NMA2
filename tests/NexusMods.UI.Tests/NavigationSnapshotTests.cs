using System.Collections.Immutable;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.Features.Updates;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class NavigationSnapshotTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task DiscoveryDoesNotShowTheEmptyStateWhileSearching()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registry = Substitute.For<IGameRegistry>();
        registry.LocateGameInstallations().Returns(_ =>
        {
            var onUi = Dispatcher.UIThread.CheckAccess();
            started.TrySetResult(onUi);
            if (!onUi && !release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            return ImmutableArray<GameInstallation>.Empty;
        });

        await WindowHost.OnUi(async () =>
        {
            var model = ActivatorUtilities.CreateInstance<MyGamesViewModel>(services, registry);
            var view = new MyGamesView { DataContext = model };
            var window = new Window { Content = view, Width = 940, Height = 620 };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try
            {
                window.Show();
                Assert.False(await started.Task.WaitAsync(timeout.Token));
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                var empty = view.FindControl<EmptyState>("DetectedGamesEmptyState")!;
                var searching = view.FindControl<TextBlock>("DiscoveryProgress")!;
                Assert.True(searching.IsEffectivelyVisible);
                Assert.Equal(UiText.GamesSearching, searching.Text);
                Assert.False(empty.IsActive);
                Assert.False(empty.IsEffectivelyVisible);

                release.Set();
                while (model.IsDetecting) await Task.Delay(10, timeout.Token);
                window.UpdateLayout();
                Assert.False(searching.IsEffectivelyVisible);
                Assert.True(empty.IsEffectivelyVisible);
                Assert.True(empty.IsActive);
                Assert.Equal(UiText.GamesMissing, model.DetectionStatus);
            }
            finally
            {
                release.Set();
                window.Close();
            }
        });
    }

    [Fact]
    public async Task VersionsWaitForTheCurrentReadAndIgnoreLateOrCancelledResults()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            window.OpenTool(ModTool.Versions);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var tool = Assert.IsType<ModToolsView>(window.ActiveTool);
            var panel = Assert.IsType<VersionPanel>(tool.Versions);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            async Task WaitAsync()
            {
                while (tool.Busy != Operation.None) await Task.Delay(10, timeout.Token);
                window.UpdateLayout();
            }

            await WaitAsync();
            var api = Substitute.For<IUpdateCatalog>();
            api.Pending().Returns(Array.Empty<PendingBatch>());
            var property = typeof(ArchiveInputPanel).GetProperty("Catalog", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(property);
            property.SetValue(panel, api);
            var empty = panel.FindControl<StackPanel>("VersionEmpty")!;
            var table = panel.FindControl<ListBox>("VersionList")!;
            var summary = panel.FindControl<Button>("VAll")!;

            void NoResultsYet()
            {
                Assert.False(empty.IsEffectivelyVisible);
                Assert.False(summary.IsEffectivelyVisible);
                Assert.False(table.IsEffectivelyVisible);
                Assert.Empty(table.Items);
                Assert.Null(table.SelectedItem);
                Assert.False(panel.FindControl<Button>("CleanVersionsButton")!.IsEffectivelyVisible);
                Assert.False(panel.FindControl<Button>("UpdateAllButton")!.IsEffectivelyVisible);
            }

            foreach (var action in new[] { "leave", "cancel", "fail", "empty" })
            {
                var reply = new TaskCompletionSource<ModChoice[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                api.ReadAsync(Arg.Any<LoadoutId?>(), Arg.Any<CancellationToken>()).Returns(_ =>
                {
                    started.TrySetResult();
                    return reply.Task;
                });
                panel.Leave();
                panel.Refresh();
                try
                {
                    await started.Task.WaitAsync(timeout.Token);
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    Assert.Equal(Operation.ReadVersions, tool.Busy);
                    Assert.True(tool.FindControl<Grid>("BusyPanel")!.IsEffectivelyVisible);
                    NoResultsYet();
                    if (action == "leave") panel.Leave();
                    if (action == "cancel") tool.RequestCancellation();
                    if (action == "fail") reply.SetException(new IOException("Synthetic catalog unavailable"));
                    else reply.SetResult([]);
                    await WaitAsync();

                    if (action == "empty")
                    {
                        Assert.True(empty.IsEffectivelyVisible);
                        Assert.True(summary.IsEffectivelyVisible);
                        Assert.Equal(UiText.VEmpty, panel.FindControl<TextBlock>("VersionEmptyTitle")!.Text);
                    }
                    else
                    {
                        NoResultsYet();
                        if (action is "cancel" or "fail")
                        {
                            Assert.True(tool.FindControl<Border>("NoticePanel")!.IsEffectivelyVisible);
                            Assert.Equal(action == "cancel" ? UiText.Cancelled : UiText.VLoadFail,
                                tool.FindControl<TextBlock>("Notice")!.Text);
                        }
                    }
                }
                finally
                {
                    reply.TrySetResult([]);
                }
            }
        });
    }
}
