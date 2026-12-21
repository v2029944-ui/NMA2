using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.App.UI.Controls.Search;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class SearchAlignmentTests(AvaloniaApp app)
{
    [Theory]
    [InlineData(100)]
    [InlineData(125)]
    [InlineData(150)]
    [InlineData(200)]
    public async Task HintTextCaretAndIconsStayCentered(int scalePercent)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var search = new SearchControl();
            search.ToggleSearchPanelVisibility();
            using var versions = new VersionPanel();
            var archive = new ArchivePanel();
            var import = new NmaImportView();
            var toolbar = search.FindControl<TextBox>("SearchTextBox")!;
            var query = versions.FindControl<TextBox>("VersionSearch")!;
            var lookup = versions.FindControl<TextBox>("PageInput")!;
            var filter = archive.FindControl<TextBox>("SearchBox")!;
            var find = import.FindControl<TextBox>("SearchBox")!;
            var other = new Button { Content = "Другой элемент" };

            // Exercise the real fields without opening a profile or reading an import source.
            var tools = new StackPanel();
            tools.Styles.Add(new StyleInclude(new Uri("avares://NexusMods.App.UI/"))
            {
                Source = new Uri("avares://NexusMods.App.UI/Styles/ModToolsStyles.axaml"),
            });
            var fields = new StackPanel { Spacing = 6, Children = { search, tools, other } };
            foreach (var box in new[] { query, lookup, filter, find })
            {
                Assert.IsAssignableFrom<Panel>(box.Parent).Children.Remove(box);
                (box == find ? fields : tools).Children.Add(box);
            }

            var scale = scalePercent / 100.0;
            var window = new Window
            {
                Width = 910,
                Height = 620,
                Content = new LayoutTransformControl { LayoutTransform = new ScaleTransform(scale, scale), Child = fields },
            };
            try
            {
                window.Show();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                using var first = window.CaptureRenderedFrame();
                Assert.NotNull(first);
                var origin = fields.TranslatePoint(default, window)!.Value;
                var scaled = fields.TranslatePoint(new Point(0, 100), window)!.Value;
                Assert.InRange(scaled.Y - origin.Y, 100 * scale - 0.5, 100 * scale + 0.5);
                foreach (var box in new[] { toolbar, query, lookup, filter, find })
                {
                    var height = box.Bounds.Height;
                    Assert.False(box.AcceptsReturn);
                    Assert.Equal(VerticalAlignment.Center, box.VerticalContentAlignment);
                    Assert.Equal(box == toolbar ? 4d : 8d, box.Padding.Left);
                    Assert.Equal(box == toolbar ? 24d : 6d, box.Padding.Right);
                    foreach (var input in new[] { "", "Проверка Щё 17" })
                    {
                        box.Text = input;
                        foreach (var focus in new[] { false, true })
                        {
                            if (focus) box.Focus(NavigationMethod.Tab);
                            else other.Focus();
                            box.SelectionStart = box.SelectionEnd = box.CaretIndex = input.Length;
                            window.UpdateLayout();
                            using var frame = window.CaptureRenderedFrame();
                            Assert.NotNull(frame);
                            Assert.Equal(focus, box.IsKeyboardFocusWithin);
                            Assert.Equal(height, box.Bounds.Height);
                            var presenter = Assert.Single(box.GetVisualDescendants().OfType<TextPresenter>());
                            var hint = Assert.Single(box.GetVisualDescendants().OfType<TextBlock>(), item => item.Name == "PART_Watermark");
                            Assert.Equal(input.Length == 0, hint.IsEffectivelyVisible);
                            Assert.Equal(input, presenter.Text ?? "");
                            if (input.Length == 0) Centered(hint, box);
                            Centered(presenter, box);
                            var getCursor = typeof(TextPresenter).GetMethod("GetCursorRectangle", BindingFlags.NonPublic | BindingFlags.Instance);
                            Assert.NotNull(getCursor);
                            var caret = Assert.IsType<Rect>(getCursor.Invoke(presenter, null));
                            Assert.True(caret.Height > 0);
                            var position = presenter.TranslatePoint(caret.Center, box)!.Value;
                            Assert.InRange(Math.Abs(position.Y - height / 2), 0, 0.5);
                        }
                    }
                }

                Centered(search.FindControl<Control>("SearchButton")!, toolbar);
                Centered(search.FindControl<Control>("SearchClearButton")!, toolbar);
                Centered(Assert.IsAssignableFrom<Control>(query.InnerLeftContent), query);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void Centered(Control part, TextBox box)
    {
        Assert.True(part.IsEffectivelyVisible);
        Assert.True(part.Bounds.Height > 0);
        var center = part.TranslatePoint(new Point(0, part.Bounds.Height / 2), box)!.Value;
        Assert.InRange(Math.Abs(center.Y - box.Bounds.Height / 2), 0, 0.5);
    }
}
