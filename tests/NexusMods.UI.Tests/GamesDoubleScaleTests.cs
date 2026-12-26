using System.Collections.ObjectModel;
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
using NexusMods.App.UI.Controls.GameWidget;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Sdk;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

/// <summary>
/// DD-30: видимость и контраст заголовка DD2 и статуса карточки предпросмотра на странице MyGames
/// при масштабе интерфейса 200% в темах Light и Dark.
/// <para>
/// Синтетика, только просмотр: карточка DD2 строится на подставных данных — подставной
/// <see cref="GamePreviewSession"/> и подставленная <see cref="IMyGamesViewModel"/>; файлы игры,
/// сохранения, моды и пользовательские данные не читаются и не изменяются. У карточки проверяется
/// бейдж <see cref="UiText.InspectOnly"/>.
/// </para>
/// <para>
/// Что именно проверяется: раскладка Avalonia при 200%. Масштаб задаётся
/// <see cref="LayoutTransformControl"/> с <see cref="ScaleTransform"/> 2x в headless-рендерере:
/// контейнер отдаёт странице 640x360 логических пикселей окна 1280x720 и рисует её в 2 раза крупнее.
/// Проверяются: видимый непустой текст, доступность через прокрутку, отсутствие обрезки текста и
/// перекрытия элементов, контраст WCAG >= 4.5 по разрешённым кистям (foreground и реальный
/// составной фон под текстом).
/// </para>
/// <para>
/// Чего этот тест НЕ делает:
/// 1) Это не проверка настоящего DPI: RenderScaling в headless остаётся 1.0, плотность растеризации,
///    хинтинг шрифтов/ClearType, масштабирование растровых ресурсов и размер окна в физических
///    пикселях не задействованы. LayoutTransform меняет именно раскладку (measure/arrange), а не DPI.
/// 2) Это не снятие пикселей: CaptureRenderedFrame только форсирует кадр, цвета пикселей не
///    сэмплируются, сглаживание, субпиксельные ореолы и реальное смешивание пикселей не измеряются.
/// </para>
/// <para>
/// Что ещё нужно измерить отдельно: реальный DPI/RenderScaling 200% на платформенном рендерере
/// (чёткость шрифтов, масштаб иконок и растров); попиксельный контраст по снятому кадру;
/// состояния наведения/фокуса/нажатия и фокусное кольцо при 200%; полосы прокрутки и их контраст;
/// промежуточные масштабы 125/150/175%, меньшее окно и минимальные размеры, длинные локализации;
/// системный масштаб текста отдельно от масштаба интерфейса; тема с пользовательским акцентом и
/// high-contrast.
/// </para>
/// </summary>
[Collection("NMA2 batch database")]
public sealed class GamesDoubleScaleTests(AvaloniaApp app)
{
    // Окно 1280x720 (720p). При 200% LayoutTransformControl отдаёт странице 640x360 логических пикселей:
    // ширины 640 достаточно шапке страницы, заголовку DD2, бейджу и статусу без горизонтальной прокрутки,
    // а высоты 360 не хватает всей странице (шапка + карточка DD2 с фактами, кнопками и Expander),
    // поэтому вертикальная прокрутка обязательна и должна возвращать заголовок и статус в область видимости.
    private const double WindowWidth = 1280;
    private const double WindowHeight = 720;
    private const double Dd2Scale = 2.0;
    private const double MinimumContrast = 4.5;
    private const double LayoutTolerance = 1.0;
    private const double WindowTolerance = 2.0;
    // Вертикальная полоса прокрутки темы Fluent может занимать часть ширины области просмотра
    // (или не занимать, если рисуется поверх). Допуск ограничивает эту разницу и при этом
    // намного меньше половины окна, поэтому масштаб раскладки 2x всё равно доказывается.
    private const double ScrollBarAllowance = 32.0;
    private const string GameName = "Dragon's Dogma 2";
    private const string Root = @"C:\Synthetic\DD2\Game";
    private const string Status = "Обнаружена синтетическая копия DD2";
    private const string Version = "1.0.0";

    private static readonly ThemeVariant[] Themes = [ThemeVariant.Light, ThemeVariant.Dark];

    private sealed class Reader() : GamePreviewSession(new GamePreview(
        GameId.From("Fixture.DD2"), GameName, Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>()))
    {
        public TaskCompletionSource<GameInspection> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
            CancellationToken cancellationToken)
        {
            var description = await Reply.Task.WaitAsync(cancellationToken);
            return new Observation(description, "fixture");
        }
    }

    private sealed class Page : IAsyncDisposable
    {
        public required Window Window { get; init; }
        public required MyGamesView View { get; init; }
        public required GamePreviewSession Session { get; init; }
        public required TextBlock Title { get; init; }
        public required TextBlock Badge { get; init; }
        public required TextBlock Summary { get; init; }
        public required ScrollViewer Scroll { get; init; }
        public required Button Locate { get; init; }
        public required Button Refresh { get; init; }

        public ValueTask DisposeAsync()
        {
            Window.Close();
            return ValueTask.CompletedTask;
        }
    }

    private static GameInspection Report() => new(DateTimeOffset.UnixEpoch, [Root], Root, Status, Version,
        [
            new InspectionFact("Lua", UiText.InspectNoRecord),
            new InspectionFact("PAK", UiText.InspectUnknownMode),
            new InspectionFact("Lua + PAK", UiText.InspectUnverified),
        ],
        [new InspectionFact("BuildID", "synthetic")],
        []);

    [Fact]
    public async Task Dd2TitleAndStatusStayVisibleWithContrastAtTwoHundredPercentInBothThemes()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            Assert.NotNull(Application.Current);
            var application = Application.Current!;
            var requested = application.RequestedThemeVariant;
            await using var page = await OpenDd2PageAsync();
            var palettes = new Dictionary<ThemeVariant, (Color Foreground, Color Backdrop)>();
            for (var pass = 0; pass < 2; pass++)
            {
                foreach (var variant in Themes)
                {
                    var phase = $"{variant} pass {pass + 1}";
                    page.Window.RequestedThemeVariant = variant;
                    Frame(page.Window);
                    await UntilAsync(() => LaidOut(page.Title) && LaidOut(page.Summary),
                        $"{phase}: DD2 title/status layout did not settle");
                    AssertLayoutScale(page, phase);

                    page.Scroll.Offset = default;
                    Frame(page.Window);
                    ScrollToVisible(page.Scroll, page.Title, page.Window);
                    AssertVisible(page, page.Title, phase, "title");
                    AssertVisible(page, page.Badge, phase, "badge");
                    AssertNoTextClipping(page.Title, $"{phase}: title");
                    AssertNoTextClipping(page.Badge, $"{phase}: badge");
                    AssertText(page.Title, page.Session.Card.DisplayName, true, $"{phase}: title");
                    var colors = (ForegroundColor(page.Title), Backdrop(page.Title, page.Window));
                    var titleContrast = Contrast(page.Title, page.Window);

                    ScrollToVisible(page.Scroll, page.Summary, page.Window);
                    AssertVisible(page, page.Summary, phase, "status");
                    AssertNoTextClipping(page.Summary, $"{phase}: status");
                    AssertText(page.Summary, Status, false, $"{phase}: status");
                    AssertText(page.Summary, Version, false, $"{phase}: status version");
                    AssertText(page.Badge, UiText.InspectOnly, true, $"{phase}: badge");
                    var statusContrast = Contrast(page.Summary, page.Window);

                    Assert.True(titleContrast >= MinimumContrast,
                        $"{phase}: DD2 title contrast {titleContrast:F2} < {MinimumContrast}");
                    Assert.True(statusContrast >= MinimumContrast,
                        $"{phase}: DD2 status contrast {statusContrast:F2} < {MinimumContrast}");
                    AssertNoOverlap(phase, page.Window,
                        ("title", page.Title), ("badge", page.Badge), ("status", page.Summary),
                        ("locate", page.Locate), ("refresh", page.Refresh));

                    if (pass == 0) palettes[variant] = colors;
                    else Assert.Equal(palettes[variant], colors);

                    AssertScrollable(page, phase);
                }
            }

            Assert.NotEqual(palettes[ThemeVariant.Light], palettes[ThemeVariant.Dark]);
            Assert.Equal(requested, application.RequestedThemeVariant);
        });
    }

    private static IMyGamesViewModel Model(GamePreviewSession session)
    {
        var model = Substitute.For<IMyGamesViewModel>();
        model.IsDetecting.Returns(false);
        model.DetectionStatus.Returns(string.Empty);
        model.PreviewGames.Returns(new[] { session });
        model.InstalledGames.Returns(new ReadOnlyObservableCollection<IGameWidgetViewModel>(
            new ObservableCollection<IGameWidgetViewModel>()));
        model.SupportedGames.Returns(new ReadOnlyObservableCollection<IViewModelInterface>(
            new ObservableCollection<IViewModelInterface>()));
        return model;
    }

    private static async Task<Page> OpenDd2PageAsync()
    {
        var reader = new Reader();
        reader.Reply.SetResult(Report());
        var view = new MyGamesView { DataContext = Model(reader) };
        var window = new Window
        {
            Width = WindowWidth,
            Height = WindowHeight,
            Content = new LayoutTransformControl
            {
                Child = view,
                LayoutTransform = new ScaleTransform(Dd2Scale, Dd2Scale),
            },
        };
        window.Show();
        try
        {
            Frame(window);
            await UntilAsync(() => IsDd2CardReady(view, reader), "DD2 preview card with title and status was not rendered");
            var previews = Find<ItemsControl>(view, "PreviewGamesControl");
            Assert.True(previews.IsEffectivelyVisible, "PreviewGamesControl is not visible");
            var card = Assert.Single(view.GetVisualDescendants().OfType<GameInspectionCard>());
            Assert.Contains<Visual>(card, previews.GetVisualDescendants());
            Assert.Equal(GameName, reader.Card.DisplayName);
            Assert.False(string.IsNullOrWhiteSpace(UiText.InspectOnly));
            var title = Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == reader.Card.DisplayName);
            var badge = Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == UiText.InspectOnly);
            var summary = Find<TextBlock>(card, "ResultSummary");
            return new Page
            {
                Window = window,
                View = view,
                Session = reader,
                Title = title,
                Badge = badge,
                Summary = summary,
                Scroll = Assert.Single(summary.GetVisualAncestors().OfType<ScrollViewer>()),
                Locate = Find<Button>(card, "Locate"),
                Refresh = Find<Button>(card, "RefreshInspection"),
            };
        }
        catch
        {
            window.Close();
            throw;
        }
    }

    private static bool IsDd2CardReady(MyGamesView view, GamePreviewSession session)
    {
        if (session.State.Result is null) return false;
        var card = view.GetVisualDescendants().OfType<GameInspectionCard>().FirstOrDefault();
        if (card is null || !card.IsEffectivelyVisible) return false;
        var texts = card.GetVisualDescendants().OfType<TextBlock>().ToArray();
        var summary = texts.FirstOrDefault(text => text.Name == "ResultSummary");
        if (summary?.Text is not { } summaryText) return false;
        return summaryText.Contains(Status, StringComparison.Ordinal) &&
               summaryText.Contains(Version, StringComparison.Ordinal) &&
               texts.Any(text => text.Text == session.Card.DisplayName) &&
               texts.Any(text => text.Text == UiText.InspectOnly);
    }

    private static bool LaidOut(TextBlock text) =>
        text.IsEffectivelyVisible &&
        text.IsAttachedToVisualTree() &&
        text.Bounds.Width > 0 &&
        text.Bounds.Height > 0;

    private static void AssertLayoutScale(Page page, string phase)
    {
        var logicalWidth = page.Window.Bounds.Width / Dd2Scale;
        var logicalHeight = page.Window.Bounds.Height / Dd2Scale;
        // Сама страница получает от LayoutTransformControl ровно половину окна в логических пикселях.
        Assert.True(Math.Abs(page.View.Bounds.Width - logicalWidth) <= LayoutTolerance,
            $"{phase}: page layout width {page.View.Bounds.Width:F2} != {logicalWidth:F2} for 200% layout scale");
        Assert.True(Math.Abs(page.View.Bounds.Height - logicalHeight) <= LayoutTolerance,
            $"{phase}: page layout height {page.View.Bounds.Height:F2} != {logicalHeight:F2} for 200% layout scale");
        // Область просмотра равна половине окна за вычетом, возможно, полосы прокрутки.
        Assert.True(page.Scroll.Viewport.Width <= logicalWidth + LayoutTolerance,
            $"{phase}: page viewport width {page.Scroll.Viewport.Width:F2} > {logicalWidth:F2} for 200% layout scale");
        Assert.True(page.Scroll.Viewport.Width >= logicalWidth - ScrollBarAllowance,
            $"{phase}: page viewport width {page.Scroll.Viewport.Width:F2} < {logicalWidth:F2} - {ScrollBarAllowance} for 200% layout scale");
        Assert.True(page.Scroll.Viewport.Height <= logicalHeight + LayoutTolerance,
            $"{phase}: page viewport height {page.Scroll.Viewport.Height:F2} > {logicalHeight:F2} for 200% layout scale");
        Assert.True(page.Scroll.Viewport.Height >= logicalHeight - ScrollBarAllowance,
            $"{phase}: page viewport height {page.Scroll.Viewport.Height:F2} < {logicalHeight:F2} - {ScrollBarAllowance} for 200% layout scale");
    }

    private static void ScrollToVisible(ScrollViewer scroll, Control element, Window window)
    {
        Frame(window);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var rect = RectIn(element, scroll);
            var viewport = scroll.Viewport;
            var delta = rect.Y < 0
                ? rect.Y - 8
                : rect.Bottom > viewport.Height
                    ? rect.Bottom - viewport.Height + 8
                    : 0;
            if (Math.Abs(delta) < 0.01) return;
            var max = Math.Max(0, scroll.Extent.Height - viewport.Height);
            scroll.Offset = new Vector(scroll.Offset.X, Math.Clamp(scroll.Offset.Y + delta, 0, max));
            Frame(window);
        }

        var final = RectIn(element, scroll);
        var area = new Rect(0, 0, scroll.Viewport.Width, scroll.Viewport.Height);
        Assert.True(Inside(final, area, LayoutTolerance),
            $"Element is not reachable via scrolling: {final} vs viewport {area}");
    }

    private static void AssertVisible(Page page, TextBlock element, string phase, string what)
    {
        var label = $"{phase}: {what}";
        Assert.True(element.IsEffectivelyVisible, $"{label} is not effectively visible");
        Assert.True(element.Bounds.Width > 0 && element.Bounds.Height > 0, $"{label} has empty bounds {element.Bounds}");
        var local = RectIn(element, page.Scroll);
        var viewport = new Rect(0, 0, page.Scroll.Viewport.Width, page.Scroll.Viewport.Height);
        Assert.True(Inside(local, viewport, LayoutTolerance),
            $"{label} is outside the page scroll viewport: {local} vs {viewport}");
        var rendered = RectIn(element, page.Window);
        Assert.True(rendered.Width > 0 && rendered.Height > 0, $"{label} is not rendered: {rendered}");
        foreach (var ancestor in element.GetVisualAncestors())
        {
            if (ancestor is Window) break;
            if (!ancestor.ClipToBounds) continue;
            var clip = RectIn(ancestor, page.Window);
            Assert.True(Inside(rendered, clip, WindowTolerance),
                $"{label} is clipped by {ancestor.GetType().Name}: {rendered} vs {clip}");
        }
    }

    private static void AssertNoTextClipping(TextBlock text, string what)
    {
        Assert.Equal(TextTrimming.None, text.TextTrimming);
        var horizontalMargin = text.Margin.Left + text.Margin.Right;
        var verticalMargin = text.Margin.Top + text.Margin.Bottom;
        Assert.True(text.Bounds.Width > 0 && text.Bounds.Height > 0, $"{what}: text bounds are empty {text.Bounds}");
        Assert.True(text.Bounds.Width + horizontalMargin + LayoutTolerance >= text.DesiredSize.Width,
            $"{what}: text width {text.Bounds.Width:F2} (+margin {horizontalMargin:F2}) is below desired {text.DesiredSize.Width:F2}");
        Assert.True(text.Bounds.Height + verticalMargin + LayoutTolerance >= text.DesiredSize.Height,
            $"{what}: text height {text.Bounds.Height:F2} (+margin {verticalMargin:F2}) is below desired {text.DesiredSize.Height:F2}");
    }

    private static void AssertText(TextBlock text, string expected, bool exact, string what)
    {
        Assert.True(text.IsEffectivelyVisible, $"{what}: text is not effectively visible");
        Assert.False(string.IsNullOrWhiteSpace(text.Text), $"{what}: text is empty");
        if (exact) Assert.Equal(expected, text.Text);
        else Assert.Contains(expected, text.Text, StringComparison.Ordinal);
    }

    private static void AssertNoOverlap(string phase, Window window, params (string Name, Control Element)[] parts)
    {
        for (var first = 0; first < parts.Length; first++)
        {
            for (var second = first + 1; second < parts.Length; second++)
            {
                var firstRect = RectIn(parts[first].Element, window);
                var secondRect = RectIn(parts[second].Element, window);
                Assert.False(firstRect.Intersects(secondRect),
                    $"{phase}: {parts[first].Name} {firstRect} overlaps {parts[second].Name} {secondRect}");
            }
        }
    }

    private static void AssertScrollable(Page page, string phase)
    {
        var scroll = page.Scroll;
        var window = page.Window;
        var viewport = new Rect(0, 0, scroll.Viewport.Width, scroll.Viewport.Height);
        Assert.True(scroll.Extent.Width <= viewport.Width + LayoutTolerance,
            $"{phase}: page overflows horizontally at 200%: {scroll.Extent.Width:F2} > {viewport.Width:F2}");
        Assert.True(scroll.Extent.Height > viewport.Height + LayoutTolerance,
            $"{phase}: page does not overflow vertically at 200%: extent {scroll.Extent.Height:F2} <= viewport {viewport.Height:F2}");
        var startOffset = scroll.Offset.Y;
        var before = RectIn(page.Summary, scroll).Y;
        var max = scroll.Extent.Height - viewport.Height;
        scroll.Offset = new Vector(0, max);
        Frame(window);
        var moved = before - RectIn(page.Summary, scroll).Y;
        var delta = scroll.Offset.Y - startOffset;
        Assert.True(delta > 0, $"{phase}: vertical offset did not move: {scroll.Offset.Y:F2}");
        Assert.True(Math.Abs(moved - delta) <= LayoutTolerance,
            $"{phase}: content moved {moved:F2} for scroll delta {delta:F2}");
        scroll.Offset = default;
        Frame(window);
        Assert.True(Inside(RectIn(page.Title, scroll), viewport, LayoutTolerance),
            $"{phase}: title is not visible after scrolling back to the top");
        Assert.True(Inside(RectIn(page.Summary, scroll), viewport, LayoutTolerance),
            $"{phase}: status is not visible after scrolling back to the top");
    }

    private static double Contrast(TextBlock text, Window window)
    {
        var foreground = Assert.IsAssignableFrom<ISolidColorBrush>(text.Foreground);
        var background = Backdrop(text, window);
        return Ratio(Over(foreground, background), background);
    }

    private static Color ForegroundColor(TextBlock text) =>
        Assert.IsAssignableFrom<ISolidColorBrush>(text.Foreground).Color;

    private static Color Backdrop(Visual element, Window window)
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

    private static async Task UntilAsync(Func<bool> condition, string because)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(10);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        Assert.True(condition(), because);
    }

    private static void Frame(Window window)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }

    private static Rect RectIn(Visual element, Visual ancestor)
    {
        var origin = element.TranslatePoint(default, ancestor);
        var end = element.TranslatePoint(new Point(element.Bounds.Width, element.Bounds.Height), ancestor);
        Assert.NotNull(origin);
        Assert.NotNull(end);
        return new Rect(origin.Value.X, origin.Value.Y, end.Value.X - origin.Value.X, end.Value.Y - origin.Value.Y);
    }

    private static bool Inside(Rect inner, Rect outer, double tolerance = 0) =>
        inner.X >= outer.X - tolerance &&
        inner.Y >= outer.Y - tolerance &&
        inner.Right <= outer.Right + tolerance &&
        inner.Bottom <= outer.Bottom + tolerance;

    private static T Find<T>(Control root, string name) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => control.Name == name);
}
