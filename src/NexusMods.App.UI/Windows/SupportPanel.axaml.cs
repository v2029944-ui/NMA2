using Avalonia.Controls;
using Avalonia.Interactivity;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Windows;

public partial class SupportPanel : UserControl
{
    internal SupportActions? Report { get; init; }

    public SupportPanel() => InitializeComponent();

    private void Open(object? sender, RoutedEventArgs e) => Run((report, _) =>
    {
        report.OpenLogs();
        return Task.FromResult(string.Empty);
    });

    private void Copy(object? sender, RoutedEventArgs e) => Run(async (report, owner) =>
    {
        await report.CopyAsync(owner).ConfigureAwait(true);
        return UiText.DiagnosticsCopied;
    });

    private void Export(object? sender, RoutedEventArgs e) => Run(async (report, owner) =>
        await report.ExportAsync(owner.StorageProvider).ConfigureAwait(true) ? UiText.DiagnosticsExported : string.Empty);

    private void Run(Func<SupportActions, Window, Task<string>> action) => UiOperation.Run(this, async () =>
    {
        if (!Actions.IsEnabled || TopLevel.GetTopLevel(this) is not Window owner) return;
        Actions.IsEnabled = false;
        Result.IsVisible = false;
        try
        {
            var report = Report ?? new SupportActions(((MainWindow)owner).ViewModel!.Services);
            Result.Text = await action(report, owner).ConfigureAwait(true);
        }
        catch (Exception e) when (SupportDialog.CanReport(e))
        {
            NLog.LogManager.GetCurrentClassLogger().Warn(e, System.Globalization.CultureInfo.InvariantCulture, "Local diagnostics action failed");
            Result.Text = UiText.DiagnosticsFailed;
        }
        finally
        {
            Actions.IsEnabled = true;
            Result.IsVisible = !string.IsNullOrEmpty(Result.Text);
        }
    });
}
