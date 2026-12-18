using Avalonia.Controls;
using Avalonia.Interactivity;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public partial class ModToolsView
{
    private Func<string, bool, Task>? _confirmAction;
    private Control? _previousFocus;

    internal void Ask(string title, string description, string action, Func<string, bool, Task> confirm, string? name = null)
    {
        _confirmAction = confirm;
        RemovePreviousVersion.IsVisible = false;
        RetainPreviousVersion.IsVisible = false;
        RemovePreviousVersion.IsChecked = false;
        ConfirmationScroll.Offset = default;
        _previousFocus = Host?.FocusManager?.GetFocusedElement() as Control;
        ConfirmTitle.Text = title;
        ConfirmInfo.Text = description;
        ConfirmButton.Content = action;
        ConfirmButton.Classes.Set("danger", string.Equals(action, UiText.Delete, StringComparison.Ordinal));
        ConfirmName.IsVisible = name != null;
        ConfirmName.Text = name;
        ConfirmPanel.IsVisible = true;
        if (name != null)
        {
            ConfirmName.Focus();
            ConfirmName.SelectAll();
        }
        else ConfirmCancel.Focus();
    }

    private void CloseConfirm(object? sender, RoutedEventArgs e) => CloseConfirmation();

    private void CloseConfirmation()
    {
        ConfirmPanel.IsVisible = false;
        _confirmAction = null;
        RemovePreviousVersion.IsVisible = false;
        RetainPreviousVersion.IsVisible = false;
        RemovePreviousVersion.IsChecked = false;
        _previousFocus?.Focus();
        _previousFocus = null;
    }

    private void Confirm(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (Busy != Operation.None || !ConfirmPanel.IsVisible || _confirmAction is not { } confirm) return;
        var name = ConfirmName.Text?.Trim() ?? "";
        if (ConfirmName.IsVisible && name.Length == 0)
        {
            ConfirmName.Watermark = UiText.NameRequired;
            ConfirmName.Focus();
            return;
        }
        var clean = RemovePreviousVersion.IsVisible && RemovePreviousVersion.IsChecked == true;
        CloseConfirmation();
        await confirm(name, clean).ConfigureAwait(true);
    });
}
