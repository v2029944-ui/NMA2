using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class StaleVersionActionTests(AvaloniaApp app)
{
    [Fact]
    public async Task ReturningToVersionsDiscardsThePreviousActionButKeepsNewActions()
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
            var notice = tool.FindControl<Border>("NoticePanel")!;
            var empty = panel.FindControl<StackPanel>("VersionEmpty")!;
            async Task WaitForIdleAsync()
            {
                while (tool.Busy != Operation.None) await Task.Delay(10, timeout.Token);
            }

            await WaitForIdleAsync();
            var catalog = Substitute.For<IUpdateCatalog>();
            catalog.Pending().Returns(Array.Empty<PendingBatch>());
            var property = typeof(ArchiveInputPanel).GetProperty("Catalog", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(property);
            property.SetValue(panel, catalog);
            var item = EntityId.From(9876);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var old = new TaskCompletionSource<ModChoice[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            catalog.ReadAsync(Arg.Any<LoadoutId?>(), Arg.Any<CancellationToken>()).Returns(_ =>
            {
                if (Interlocked.Increment(ref calls) > 1) return Task.FromResult(Array.Empty<ModChoice>());
                started.SetResult();
                return old.Task;
            });
            try
            {
                panel.Leave();
                tool.ShowAddedVersions(item, 1);
                await started.Task.WaitAsync(timeout.Token);
                var previous = tool.CurrentToken!.Value;
                tool.Leave();
                Assert.True(previous.IsCancellationRequested);
                tool.Enter(new ModToolContext { Tool = ModTool.Versions }, null);
                await WaitForIdleAsync();
                Assert.Equal(2, calls);
                Assert.False(notice.IsVisible);
                old.SetResult([]);
                await Task.Delay(320, timeout.Token);
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                Assert.True(empty.IsEffectivelyVisible);
                Assert.False(notice.IsVisible);
                Assert.False(tool.DialogOpen);

                tool.ShowAddedVersions(item, 2);
                await WaitForIdleAsync();
                Assert.Equal(3, calls);
                Assert.True(notice.IsEffectivelyVisible);
            }
            finally
            {
                old.TrySetResult([]);
            }
        });
    }
}
