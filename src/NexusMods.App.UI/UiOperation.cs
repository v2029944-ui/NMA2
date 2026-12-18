using System.Runtime.CompilerServices;
using Avalonia.Controls;
using NexusMods.App.UI.Windows;
using NLog;

namespace NexusMods.App.UI;

internal static class UiOperation
{
    private static readonly Logger Log = LogManager.GetLogger("NexusMods.App.UI");

    // Synchronous event entry point. Keep gesture handling synchronous until the first await.
    internal static void Run(Control source, Func<Task> operation, [CallerMemberName] string name = "")
    {
        var owner = TopLevel.GetTopLevel(source) as MainWindow;
        _ = ObserveAsync(operation, name, failure =>
            owner is { IsVisible: true, ViewModel: { } vm }
                ? SupportDialog.ShowFailureAsync(owner, vm.Services, failure)
                : Task.CompletedTask);
    }

    internal static async Task ObserveAsync(Func<Task> operation, string name,
        Func<Exception, Task> report, Logger? logger = null)
    {
        try
        {
            await operation().ConfigureAwait(true);
        }
        catch (OperationCanceledException e) when (e.CancellationToken.IsCancellationRequested)
        {
            // A cancelled picker, navigation or a closing window is not an application error.
        }
        catch (Exception e) when (SupportDialog.CanReport(e))
        {
            (logger ?? Log).Warn(e, "UI operation {Operation} failed", name);
            try
            {
                await report(e).ConfigureAwait(true);
            }
            catch (Exception reportingFailure) when (SupportDialog.CanReport(reportingFailure))
            {
                (logger ?? Log).Warn(reportingFailure, System.Globalization.CultureInfo.InvariantCulture, "Unable to show diagnostic actions");
            }
        }
    }
}
