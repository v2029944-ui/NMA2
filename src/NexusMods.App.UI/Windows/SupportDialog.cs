using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Windows;

public sealed class SupportDialog : Window
{
    // Allocating and rendering another window is unsafe after a process-level failure.
    public static bool CanReport(Exception failure) =>
        failure is not (OutOfMemoryException or StackOverflowException or AccessViolationException or AppDomainUnloadedException);

    private SupportDialog(IServiceProvider services, Exception failure, bool fatal)
    {
        Title = UiText.UnhandledErrorTitle;
        Width = 560;
        MinWidth = 350;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var close = new Button { Content = UiText.Close, HorizontalAlignment = HorizontalAlignment.Right, IsCancel = true };
        close.Click += (_, _) => Close();
        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = Title, FontSize = 20, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = fatal ? UiText.FatalFailure : UiText.SessionFailed, TextWrapping = TextWrapping.Wrap },
                new SupportPanel { Report = new SupportActions(services, failure) },
                close,
            },
        };
    }

    public static Task ShowFailureAsync(Window owner, IServiceProvider services, Exception failure, bool fatal = false)
        => new SupportDialog(services, failure, fatal).ShowDialog(owner);
}
