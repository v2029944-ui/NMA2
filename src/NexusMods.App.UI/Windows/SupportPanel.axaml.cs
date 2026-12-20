using Avalonia.Controls;
using Avalonia.Interactivity;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Windows;

public partial class SupportPanel : UserControl
{
    internal SupportActions? Report { get; init; }

    public SupportPanel() => InitializeComponent();

    private void Open(object? sender, RoutedEventArgs e) => Run(sender, UiText.OpenLogs, (report, _) =>
    {
        report.OpenLogs();
        return Task.FromResult(string.Empty);
    });

    private void Copy(object? sender, RoutedEventArgs e) => Review(sender, export: false);
    private void Export(object? sender, RoutedEventArgs e) => Review(sender, export: true);

    private void Review(object? sender, bool export) => Run(sender, export ? UiText.ExportDiagnostics : UiText.CopyDiagnostics,
        async (report, owner) =>
        {
            var snapshot = await Task.Run(() => report.Capture(export)).ConfigureAwait(true);
            if (!owner.IsVisible || TopLevel.GetTopLevel(this) != owner) return string.Empty;
            var sections = await new SupportReviewWindow(snapshot, export)
                .ShowDialog<NexusMods.Abstractions.Logging.SupportSections?>(owner).ConfigureAwait(true);
            if (sections is null || !owner.IsVisible || TopLevel.GetTopLevel(this) != owner) return string.Empty;
            if (export)
                return await report.ExportAsync(owner.StorageProvider, snapshot, sections).ConfigureAwait(true)
                    ? UiText.DiagnosticsExported : string.Empty;
            await SupportActions.CopyAsync(owner, snapshot, sections).ConfigureAwait(true);
            return UiText.DiagnosticsCopied;
        });

    private void Run(object? sender, string operation, Func<SupportActions, Window, Task<string>> action) => UiOperation.Run(this, async () =>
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
            Result.Text = SupportDialog.FailureText(e, operation, UiText.DiagnosticsFailed);
        }
        finally
        {
            Actions.IsEnabled = true;
            Result.IsVisible = !string.IsNullOrEmpty(Result.Text);
            if (sender is Button button && owner.IsActive && TopLevel.GetTopLevel(button) == owner)
                button.Focus(Avalonia.Input.NavigationMethod.Tab);
        }
    });
}
