using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NexusMods.Abstractions.Logging;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Windows;

internal sealed class SupportReviewWindow : Window
{
    private readonly CheckBox _drivers;
    private readonly CheckBox _profiles;
    private readonly CheckBox _error;
    private readonly CheckBox _build;
    private readonly CheckBox _events;
    private readonly CheckBox _archiveCheck;

    private SupportSections Selected => new(
        _drivers.IsChecked == true,
        _profiles.IsChecked == true,
        _error.IsChecked == true,
        _build.IsChecked == true,
        _events.IsChecked == true)
    {
        ArchiveCheck = _archiveCheck.IsChecked == true,
    };

    internal SupportReviewWindow(SupportReport report, bool export)
    {
        Title = export ? UiText.ExportDiagnostics : UiText.CopyDiagnostics;
        Width = 600;
        Height = 640;
        MinWidth = 320;
        MinHeight = 280;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var preview = new TextBox
        {
            Name = "Preview",
            TextWrapping = TextWrapping.Wrap,
            IsReadOnly = true,
            AcceptsReturn = true,
            Height = 215,
        };
        AutomationProperties.SetName(preview, UiText.ReviewUiSample);
        ScrollViewer.SetVerticalScrollBarVisibility(preview, ScrollBarVisibility.Auto);
        var sections = new StackPanel { Spacing = 6 };
        _drivers = Add(UiText.ReviewUiDrivers, report.HasDrivers);
        _profiles = Add(UiText.ReviewUiProfiles, report.HasProfiles);
        _error = Add(UiText.ReviewUiError, report.HasError);
        _build = Add(UiText.ReviewUiBuild, export && report.HasBuild);
        _events = Add(UiText.ReviewUiEvents, export && report.HasEvents);
        _archiveCheck = Add(UiText.PkgDiagnostic, report.HasArchiveCheck);
        preview.Text = report.Preview(Selected);

        Content = BuildLayout(export, sections, preview);
        Opened += (_, _) => (sections.Children.FirstOrDefault(box => box.IsVisible) ?? preview).Focus(NavigationMethod.Tab);

        CheckBox Add(string label, bool available)
        {
            var box = new CheckBox
            {
                Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                IsVisible = available,
                IsChecked = available,
            };
            AutomationProperties.SetName(box, label);
            box.IsCheckedChanged += (_, _) => preview.Text = report.Preview(Selected);
            sections.Children.Add(box);
            return box;
        }
    }

    private Grid BuildLayout(bool export, StackPanel sections, TextBox preview)
    {
        var cancel = new Button { Content = UiText.Cancel, IsCancel = true };
        cancel.Click += (_, _) => Close();
        var confirm = new Button { Content = export ? UiText.Save : UiText.Copy, Margin = new Thickness(8, 0, 0, 0) };
        confirm.Click += (_, _) => Close(Selected);
        var buttons = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { cancel, confirm },
        };
        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Spacing = 10,
                Margin = new Thickness(0, 0, 12, 0),
                Children =
                {
                    new TextBlock { Text = Title, FontSize = 19, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = UiText.ReviewUiAlways, TextWrapping = TextWrapping.Wrap },
                    sections,
                    new TextBlock { Text = UiText.ReviewUiSample, TextWrapping = TextWrapping.Wrap },
                    preview,
                },
            },
        };
        Grid.SetRow(buttons, 1);
        return new Grid
        {
            RowDefinitions = RowDefinitions.Parse("*,Auto"),
            Margin = new Thickness(20),
            Children = { scroll, buttons },
        };
    }
}
