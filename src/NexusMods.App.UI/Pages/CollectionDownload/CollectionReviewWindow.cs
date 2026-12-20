using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NexusMods.App.UI.Windows;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.CollectionDownload;

internal sealed class CollectionReviewWindow : Window
{
    private readonly ComboBox _source = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _rows = new();
    private readonly Button _open = new() { Content = UiText.ReviewUiOpenTarget, IsEnabled = false };
    private readonly Func<int, CancellationToken, Task<string[]>> _read;
    private CancellationTokenSource? _reading;

    internal CollectionReviewWindow(string title, string[] previous, string target, bool allowOpen,
        Func<int, CancellationToken, Task<string[]>> read)
    {
        _read = read;
        Title = UiText.ReviewUiCompare;
        Width = 730;
        Height = 630;
        MinWidth = 340;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        _source.IsVisible = previous.Length > 0;
        _source.ItemsSource = previous;
        _source.SelectedIndex = previous.Length > 0 ? 0 : -1;
        _source.IsEnabled = previous.Length > 1;
        AutomationProperties.SetName(_source, UiText.ReviewUiCompare);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _rows.ItemTemplate = new FuncDataTemplate<string>((line, _) => new TextBlock
        {
            Text = line,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 3),
        });
        ScrollViewer.SetHorizontalScrollBarVisibility(_rows, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_rows, UiText.PreviewChanges);
        _open.IsVisible = allowOpen;
        _open.Click += (_, _) =>
        {
            if (_open.IsEnabled && _open.IsVisible) Close(true);
        };
        Content = LayoutFor(title, previous.Length == 0 ? target : "→ " + target, allowOpen);
        _source.SelectionChanged += (_, _) => Refresh();
        Opened += (_, _) => Refresh();
        Closed += (_, _) => _reading?.Cancel();
    }

    private Grid LayoutFor(string title, string target, bool allowOpen)
    {
        var cancel = new Button { Content = allowOpen ? UiText.Cancel : UiText.Close, IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => Close(false);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, _open } };
        var heading = new ScrollViewer
        {
            MaxHeight = 196,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Spacing = 5,
                Margin = new Thickness(0, 0, 12, 0),
                Children =
                {
                    new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    _source,
                    new TextBlock { Text = target, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = UiText.ReviewUiCompareNotice, TextWrapping = TextWrapping.Wrap },
                    _status,
                },
            },
        };
        Grid.SetRow(_rows, 1);
        Grid.SetRow(footer, 2);
        return new Grid
        {
            RowDefinitions = RowDefinitions.Parse("Auto,*,Auto"),
            RowSpacing = 10,
            Margin = new Thickness(18),
            Children = { heading, _rows, footer },
        };
    }

    private void Refresh() => UiOperation.Run(this, async () =>
    {
        var previous = _reading;
        using var operation = new CancellationTokenSource();
        _reading = operation;
        var token = operation.Token;
        _rows.ItemsSource = null;
        _open.IsEnabled = false;
        _status.Text = UiText.VLoading;
        var selected = _source.SelectedIndex;
        try
        {
            if (previous != null) await previous.CancelAsync().ConfigureAwait(true);
            var rows = await Task.Run(() => _read(selected, token), token).ConfigureAwait(true);
            if (token.IsCancellationRequested) return;
            _rows.ItemsSource = rows;
            _open.IsEnabled = true;
            _status.Text = selected < 0 ? UiText.ReviewUiSingleRevision : "";
            if (!IsKeyboardFocusWithin) _rows.Focus(NavigationMethod.Tab);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (SupportDialog.CanReport(error))
        {
            if (!token.IsCancellationRequested)
                _status.Text = SupportDialog.FailureText(error, UiText.ReviewUiCompare, UiText.ReadFailed);
        }
        finally
        {
            if (ReferenceEquals(_reading, operation)) _reading = null;
        }
    });
}
