using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.Features.Updates;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class VersionReadLifetimeTests(AvaloniaApp app)
{
    private enum Stage { Refresh, QueuePlan, QueueList }

    [Fact]
    public Task ReturnDuringAccountRefreshReopensTheList() => ReturnAsync(Stage.Refresh);

    [Fact]
    public Task ReturnDuringQueueValidationIgnoresOldAccountErrors() => ReturnAsync(Stage.QueuePlan);

    [Fact]
    public Task ReturnDuringQueueReloadDoesNotOpenAnOldReview() => ReturnAsync(Stage.QueueList);

    private async Task ReturnAsync(Stage stage)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var window = host.Window;
            window.OpenTool(ModTool.Versions);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var tool = Assert.IsType<ModToolsView>(window.ActiveTool);
            var panel = Assert.IsType<VersionPanel>(tool.Versions);
            var results = panel.FindControl<Border>("VersionResults")!;
            async Task IdleAsync()
            {
                while (tool.Busy != Operation.None) await Task.Delay(10, timeout.Token);
            }

            await IdleAsync();
            window.UpdateLayout();
            Assert.True(results.IsEffectivelyVisible);
            var profile = tool.Selected?.Id;
            var batch = new PendingBatch(Guid.NewGuid(), DateTimeOffset.UnixEpoch, null, profile?.Value.Value,
                [], false, false, false, false, []);
            var catalog = Substitute.For<IUpdateCatalog>();
            var property = typeof(ArchiveInputPanel).GetProperty("Catalog", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(property);
            property.SetValue(panel, catalog);
            var old = new TaskCompletionSource<ModChoice[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reads = 0;
            Task<ModChoice[]> Hold()
            {
                started.SetResult();
                return old.Task;
            }

            catalog.Pending().Returns(new[] { batch });
            catalog.Preview(Arg.Any<IEnumerable<ModChoice>>(), Arg.Any<IEnumerable<ModChoice>>())
                .Returns(new BatchReview([], [], []));
            catalog.ResumePlanAsync(batch, Arg.Any<CancellationToken>()).Returns(_ =>
                stage == Stage.QueuePlan ? Hold() : Task.FromResult(Array.Empty<ModChoice>()));
            catalog.ReadAsync(Arg.Any<LoadoutId?>(), Arg.Any<CancellationToken>()).Returns(_ =>
                Interlocked.Increment(ref reads) == 1 && stage != Stage.QueuePlan ? Hold() : Task.FromResult(Array.Empty<ModChoice>()));

            try
            {
                Task? resume = null;
                if (stage == Stage.Refresh) panel.AccountChanged();
                else
                {
                    panel.FindControl<Button>("TransfersButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var method = typeof(VersionPanel).GetMethod("ResumeTransfer", BindingFlags.NonPublic | BindingFlags.Instance);
                    Assert.NotNull(method);
                    resume = Assert.IsAssignableFrom<Task>(method.Invoke(panel, [batch]));
                }
                await started.Task.WaitAsync(timeout.Token);
                var previous = tool.CurrentToken!.Value;
                Assert.Equal(Operation.ReadVersions, tool.Busy);
                Assert.Equal(1, tool.FindControl<Grid>("BusyPanel")!.Opacity);
                tool.Leave();
                tool.Enter(new ModToolContext { Tool = ModTool.Versions }, null);
                if (stage == Stage.QueuePlan) old.SetException(new UnauthorizedAccessException());
                else old.SetResult([]);
                if (resume != null) await resume.WaitAsync(timeout.Token);
                await IdleAsync();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                Assert.True(results.IsEffectivelyVisible);
                Assert.True(previous.IsCancellationRequested);
                Assert.Equal(stage == Stage.QueuePlan ? 1 : 2, reads);
                Assert.Equal(profile, tool.Selected?.Id);
                Assert.False(tool.DialogOpen);
                Assert.False(tool.FindControl<Border>("NoticePanel")!.IsVisible);
                Assert.False(tool.FindControl<Grid>("BusyPanel")!.IsVisible);
                catalog.DidNotReceive().Preview(Arg.Any<IEnumerable<ModChoice>>(), Arg.Any<IEnumerable<ModChoice>>());
            }
            finally
            {
                old.TrySetResult([]);
            }
        });
    }
}
