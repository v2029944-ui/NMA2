using Avalonia.Controls;
using Avalonia.Interactivity;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Settings;

namespace NexusMods.App.UI.Windows;

public sealed partial class NxmPrompt : UserControl
{
    private NxmPreferences? _links;

    public NxmPrompt() => InitializeComponent();

    internal void ShowIfNeeded(IServiceProvider services)
    {
        _links = NxmPreferences.From(services);
        if (_links is not { OfferOnLaunch: true } links) return;
        UiOperation.Run(this, async () =>
        {
            try
            {
                var status = await links.ReadAsync(CancellationToken.None).ConfigureAwait(true);
                if (TopLevel.GetTopLevel(this) == null || !links.OfferOnLaunch) return;
                if (status.IsDefault || status.CanUnregister) links.Dismiss();
                else IsVisible = true;
            }
            catch (Exception error) when (SupportDialog.CanReport(error))
            {
                // Association discovery is optional. Manual setup remains available in Account.
                IsVisible = false;
            }
        });
    }

    private void Dismiss(object? sender, RoutedEventArgs e)
    {
        IsVisible = false;
        _links?.Dismiss();
    }

    private void OpenSettings(object? sender, RoutedEventArgs e)
    {
        Dismiss(sender, e);
        if (TopLevel.GetTopLevel(this) is MainWindow window)
            window.OpenTool(ModTool.Account, request: page => page.Account?.FocusLinkSettings());
    }
}
