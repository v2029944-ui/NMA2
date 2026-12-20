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

    internal static string FailureText(Exception error, string operation, string fallback)
    {
        // Display only known, localized messages. A server response or an exception may include a private URL.
        var (code, hint) = error switch
        {
            UnauthorizedAccessException => ("NMA2-101", UiText.ReviewUiDenied),
            TimeoutException or HttpRequestException => ("NMA2-102", UiText.ReviewUiNetwork),
            InvalidDataException => ("NMA2-103", UiText.ReviewUiData),
            IOException => ("NMA2-104", UiText.ReadFailed),
            _ => ("NMA2-100", UiText.ReviewUiRetry),
        };
        var detail = string.Equals(fallback, hint, StringComparison.Ordinal) ? hint : $"{fallback} {hint}";
        return $"{operation} · {code}{Environment.NewLine}{detail}";
    }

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
        MaxHeight = 540;
        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(24),
                Spacing = 18,
                Children =
                {
                    new TextBlock { Text = Title, FontSize = 20, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = FailureText(failure, "NMA2", fatal ? UiText.FatalFailure : UiText.SessionFailed), TextWrapping = TextWrapping.Wrap },
                    new SupportPanel { Report = new SupportActions(services, failure) },
                    close,
                },
            },
        };
        Opened += (_, _) => close.Focus(Avalonia.Input.NavigationMethod.Tab);
    }

    public static async Task ShowFailureAsync(Window owner, IServiceProvider services, Exception failure, bool fatal = false)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var previous = owner.FocusManager?.GetFocusedElement();
        await new SupportDialog(services, failure, fatal).ShowDialog(owner).ConfigureAwait(true);
        if (owner.IsVisible && previous is Control { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } control &&
            TopLevel.GetTopLevel(control) == owner) control.Focus(Avalonia.Input.NavigationMethod.Tab);
    }
}
