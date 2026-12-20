using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public partial class ModToolsView
{
    private Func<string, bool, Task>? _confirmAction;
    private Control? _previousFocus;

    internal void Ask(string title, string description, string action, Func<string, bool, Task> confirm, string? name = null)
    {
        if (DialogOpen) return;
        _confirmAction = confirm;
        RemovePreviousVersion.IsVisible = false;
        RetainPreviousVersion.IsVisible = false;
        RemovePreviousVersion.IsChecked = false;
        ConfirmationScroll.Offset = default;
        _previousFocus = Host?.FocusManager?.GetFocusedElement() as Control;
        ConfirmTitle.Text = title;
        ConfirmInfo.Text = description;
        ConfirmButton.Content = action;
        AutomationProperties.SetName(ConfirmButton, $"{action} · {title}");
        ConfirmButton.Classes.Set("danger", string.Equals(action, UiText.Delete, StringComparison.Ordinal));
        ConfirmName.IsVisible = name != null;
        ConfirmName.Watermark = UiText.ProfileName;
        AutomationProperties.SetHelpText(ConfirmName, UiText.ProfileName);
        ConfirmName.Text = name;
        ConfirmPanel.IsVisible = true;
        if (name != null)
        {
            ConfirmName.Focus(NavigationMethod.Tab);
            ConfirmName.SelectAll();
        }
        else ConfirmCancel.Focus(NavigationMethod.Tab);
    }

    private void CloseConfirm(object? sender, RoutedEventArgs e) => CloseConfirmation();

    private void CloseConfirmation()
    {
        ConfirmPanel.IsVisible = false;
        _confirmAction = null;
        RemovePreviousVersion.IsVisible = false;
        RetainPreviousVersion.IsVisible = false;
        RemovePreviousVersion.IsChecked = false;
        var previous = _previousFocus;
        _previousFocus = null;
        if (previous is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
            TopLevel.GetTopLevel(previous) == Host && previous.Focus(NavigationMethod.Tab)) return;
        FocusSelection();
    }

    private void FocusSelection()
    {
        if (Host == null || !IsEffectivelyVisible || Busy != Operation.None) return;
        if (_panel is VersionPanel versions) versions.FocusCurrentVersion();
        else if (_panel is CheckpointPanel checkpoints) checkpoints.FocusCurrentPoint();
        else if (ProfilePicker.IsVisible) ProfilePicker.Focus(NavigationMethod.Tab);
    }

    private void Confirm(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (Busy != Operation.None || !ConfirmPanel.IsVisible || _confirmAction is not { } confirm) return;
        var name = ConfirmName.Text?.Trim() ?? "";
        if (ConfirmName.IsVisible && name.Length == 0)
        {
            ConfirmName.Text = "";
            ConfirmName.Watermark = UiText.NameRequired;
            AutomationProperties.SetHelpText(ConfirmName, UiText.NameRequired);
            ConfirmName.Focus();
            return;
        }
        var clean = RemovePreviousVersion.IsVisible && RemovePreviousVersion.IsChecked == true;
        CloseConfirmation();
        await confirm(name, clean).ConfigureAwait(true);
        if (!DialogOpen && Host?.FocusManager?.GetFocusedElement() is null) FocusSelection();
    });
}
