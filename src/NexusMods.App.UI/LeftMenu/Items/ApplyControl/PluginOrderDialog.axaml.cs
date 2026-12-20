using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.LeftMenu.Items;

internal sealed partial class PluginOrderDialog : Window
{
    public PluginOrderDialog()
    {
        InitializeComponent();
        Cancel.Click += (_, _) => Close(false);
        Apply.Click += (_, _) => Close(true);
        Opened += (_, _) => Cancel.Focus();
    }

    internal static Task<bool> ConfirmAsync(PluginOrderPreview order) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
                return Task.FromResult(false);

            var dialog = new PluginOrderDialog();
            dialog.ShowEntries(order.Positions);
            return dialog.ShowDialog<bool>(owner);
        });

    internal void ShowEntries(IReadOnlyList<PluginPosition> entries)
    {
        Entries.ItemsSource = entries.Select(Describe).ToArray();
        Apply.IsEnabled = !entries.Any(row => row.BlocksDeployment);
    }

    internal static string Describe(PluginPosition row)
    {
        static string Position(int? value) => value switch
        {
            null => "—",
            0 => UiText.ExternalOff,
            _ => value.Value.ToString(CultureInfo.CurrentCulture),
        };

        var reason = row switch
        {
            { Implicit: true } => UiText.GameReviewImplicit,
            { After: null } => UiText.GameReviewRemoved,
            { Priority: null, After: > 0, ExternalHeaderRead: false } => UiText.GameReviewUnreadable,
            { Priority: null } => UiText.GameReviewExternal,
            _ => $"{UiText.Priority} {row.Priority}",
        };
        if (row.BlocksDeployment) reason += " " + UiMessage.Format(UiText.GameReviewBlocked, row.Name);
        if (row.Master) reason += " · " + UiText.GameReviewMaster;
        if (row.Dependencies.Length > 0) reason += $" · {UiText.Dependencies} — {row.Dependencies}";
        return $"{Position(row.Before)} → {Position(row.After)}    {row.Name}\n{reason}";
    }
}
