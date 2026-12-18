using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.Abstractions.Logging;
using NexusMods.App.UI;
using NexusMods.App.UI.Windows;
using NexusMods.UI.Tests.Framework;
using NLog;
using NLog.Config;
using NLog.Targets;

namespace NexusMods.UI.Tests;

public class UiOperationTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task UnexpectedFailureProducesALocalLogAndADismissibleDialog()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var factory = new LogFactory();
        var target = new MemoryTarget { Layout = LogPrivacy.LayoutFor("${message:withexception=true}") };
        var config = new LoggingConfiguration(factory);
        config.AddRuleForAllLevels(target);
        factory.Configuration = config;
        await WindowHost.OnUi(async () =>
        {
            var task = UiOperation.ObserveAsync(async () =>
            {
                await Task.Yield();
                throw new InvalidDataException("api-key=test-only");
            }, "ExportFailure", error => SupportDialog.ShowFailureAsync(host.Window, services, error),
                factory.GetLogger("NexusMods.App.UI"));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var dialog = Assert.Single(host.Window.OwnedWindows.OfType<SupportDialog>());
            try
            {
                dialog.UpdateLayout();
                Assert.True(dialog.IsVisible);
                Assert.NotNull(dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ExportReport"));
            }
            finally
            {
                dialog.Close();
            }
            await task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(host.Window.IsVisible);
        });
        var line = Assert.Single(target.Logs);
        Assert.Contains("ExportFailure", line);
        Assert.Contains("InvalidDataException", line);
        Assert.DoesNotContain("test-only", line);
    }

    [Fact]
    public async Task RequestedCancellationDoesNotOpenAnErrorDialog()
    {
        var reports = 0;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await UiOperation.ObserveAsync(() => Task.FromCanceled(cancellation.Token), "Cancelled", _ =>
        {
            reports++;
            return Task.CompletedTask;
        });
        Assert.Equal(0, reports);
    }
}
