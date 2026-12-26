using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using NexusMods.App.UI.Windows;
using NLog;

namespace NexusMods.App.UI;

internal static class UiOperation
{
    private static readonly Logger Log = LogManager.GetLogger("NexusMods.App.UI");

    // Synchronous event entry point. Keep gesture handling synchronous until the first await.
    internal static void Run(Control source, Func<Task> operation, [CallerMemberName] string name = "") =>
        RunCore(source, operation, name, localInspection: false);

    internal static void Inspect(Control source, Func<Task> operation, [CallerMemberName] string name = "") =>
        RunCore(source, operation, name, localInspection: true);

    private static void RunCore(Control source, Func<Task> operation, string name, bool localInspection)
    {
        var owner = TopLevel.GetTopLevel(source) as MainWindow;
        _ = ObserveAsync(operation, name, failure =>
            owner is { IsVisible: true, ViewModel: { } vm }
                ? SupportDialog.ShowFailureAsync(owner, vm.Services, failure)
                : Task.CompletedTask, localInspection: localInspection);
    }

    internal static async Task ObserveAsync(Func<Task> operation, string name,
        Func<Exception, Task> report, Logger? logger = null, bool localInspection = false)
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
            // Unexpected parser and picker exceptions can contain the selected path, a URL or raw file text.
            // The in-process error dialog still receives the original exception with its call stack.
            if (localInspection)
                (logger ?? Log).Warn(CultureInfo.InvariantCulture, "Local inspection {0} failed ({1})", name, e.GetType().Name);
            else
                (logger ?? Log).Warn(e, "UI operation {Operation} failed", name);
            try
            {
                await report(e).ConfigureAwait(true);
            }
            catch (Exception reportingFailure) when (SupportDialog.CanReport(reportingFailure))
            {
                if (localInspection)
                    (logger ?? Log).Warn(CultureInfo.InvariantCulture, "Local inspection dialog failed ({0})", reportingFailure.GetType().Name);
                else
                    (logger ?? Log).Warn(reportingFailure, CultureInfo.InvariantCulture, "Unable to show diagnostic actions");
            }
        }
    }
}
