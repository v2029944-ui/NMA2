using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Controls.PageHeader;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ContrastRegressionTests(AvaloniaApp app)
{
    private const double MinimumContrast = 4.5;
    private const string Root = "Игровая библиотека / Контраст / Искусственная установка";
    private const string Status = "Обнаружена тестовая копия";

    private sealed class Reader() : GamePreviewSession(new GamePreview(
        GameId.From("Fixture.Contrast"), "Тестовая игра", Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>()))
    {
        public TaskCompletionSource<GameInspection> Reply { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
            CancellationToken cancellationToken)
        {
            var description = await Reply.Task.WaitAsync(cancellationToken);
            return new Observation(description, "fixture");
        }
    }

    private static GameInspection Report() => new(DateTimeOffset.UnixEpoch, [Root], Root, Status, "1.2.3",
        [new InspectionFact("Lua", UiText.InspectNoRecord)], [], []);

    [Fact]
    public async Task CardTitleAndStatusKeepContrastAgainstTheCardSurfaceInBothThemes()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var reader = new Reader();
            reader.Reply.SetResult(Report());
            var card = new GameInspectionCard { DataContext = reader };
            var window = new Window { Width = 820, Height = 720, Content = card };
            try
            {
                window.Show();
                Frame(window);
                await UntilAsync(() => reader.State.Result is not null &&
                    Find<TextBlock>(card, "ResultSummary").Text?.Contains(Status, StringComparison.Ordinal) == true);
                var title = Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text == reader.Card.DisplayName);
                Assert.False(string.IsNullOrEmpty(title.Text));

                foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    window.RequestedThemeVariant = variant;
                    Frame(window);

                    var summary = Find<TextBlock>(card, "ResultSummary");
                    var progress = Find<TextBlock>(card, "ReadProgress");
                    Assert.Contains(Status, summary.Text, StringComparison.Ordinal);
                    Assert.False(string.IsNullOrEmpty(progress.Text));
                    Assert.True(Contrast(title, window) >= MinimumContrast,
                        $"Card title contrast for {variant}: {Contrast(title, window):F2}");
                    Assert.True(Contrast(summary, window) >= MinimumContrast,
                        $"Card status contrast for {variant}: {Contrast(summary, window):F2}");
                    Assert.True(Contrast(progress, window) >= MinimumContrast,
                        $"Card progress contrast for {variant}: {Contrast(progress, window):F2}");
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task PageHeaderAndDiscoveryStatusKeepContrastInBothThemesWithoutChangingTheApplicationTheme()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            Assert.NotNull(Application.Current);
            var application = Application.Current!;
            var requested = application.RequestedThemeVariant;
            var view = new MyGamesView { DataContext = Substitute.For<IMyGamesViewModel>() };
            var window = new Window { Width = 900, Height = 700, Content = view };
            try
            {
                window.Show();
                Frame(window);
                var header = Assert.Single(view.GetVisualDescendants().OfType<PageHeader>());

                foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    window.RequestedThemeVariant = variant;
                    Frame(window);

                    foreach (var part in new[] { "TitleTextBlock", "DescriptionTextBlock" })
                    {
                        var text = Assert.Single(header.GetVisualDescendants().OfType<TextBlock>(), block => block.Name == part);
                        Assert.False(string.IsNullOrEmpty(text.Text));
                        Assert.True(Contrast(text, window) >= MinimumContrast,
                            $"Page header {part} contrast for {variant}: {Contrast(text, window):F2}");
                    }

                    var status = Find<TextBlock>(view, "DiscoveryProgress");
                    Assert.False(string.IsNullOrEmpty(status.Text));
                    Assert.True(Contrast(status, window) >= MinimumContrast,
                        $"Discovery status contrast for {variant}: {Contrast(status, window):F2}");
                }

                Assert.Equal(requested, application.RequestedThemeVariant);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static double Contrast(TextBlock text, Window window)
    {
        var foregroundBrush = Assert.IsAssignableFrom<ISolidColorBrush>(text.Foreground);
        var background = BackgroundBehind(text, window);
        return Ratio(Over(foregroundBrush, background), background);
    }

    private static Color BackgroundBehind(Visual element, Window window)
    {
        var layers = new List<ISolidColorBrush>();
        foreach (var ancestor in element.GetVisualAncestors())
        {
            var brush = ancestor switch
            {
                Border border => border.Background,
                Panel panel => panel.Background,
                TemplatedControl templated => templated.Background,
                _ => null,
            };
            if (brush is ISolidColorBrush solid) layers.Add(solid);
            if (ReferenceEquals(ancestor, window)) break;
        }

        if (layers.Count == 0) layers.Add(Assert.IsAssignableFrom<ISolidColorBrush>(window.Background));

        var result = Color.FromArgb(255, 0, 0, 0);
        for (var index = layers.Count - 1; index >= 0; index--) result = Over(layers[index], result);
        return result;
    }

    private static Color Over(ISolidColorBrush brush, Color under)
    {
        var alpha = brush.Color.A / 255d * brush.Opacity;
        if (alpha <= 0) return under;
        if (alpha >= 1) return Color.FromArgb(255, brush.Color.R, brush.Color.G, brush.Color.B);

        static byte Mix(byte upper, byte lower, double weight) =>
            (byte)Math.Round(upper * weight + lower * (1 - weight));

        return Color.FromArgb(255,
            Mix(brush.Color.R, under.R, alpha),
            Mix(brush.Color.G, under.G, alpha),
            Mix(brush.Color.B, under.B, alpha));
    }

    private static double Ratio(Color first, Color second)
    {
        var left = Luminance(first);
        var right = Luminance(second);
        return (Math.Max(left, right) + 0.05) / (Math.Min(left, right) + 0.05);
    }

    private static double Luminance(Color color)
    {
        static double Channel(byte value)
        {
            var channel = value / 255d;
            return channel <= 0.03928 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(10);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        Assert.True(condition());
    }

    private static void Frame(Window window)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }

    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);
}
