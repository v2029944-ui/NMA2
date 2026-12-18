using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Controls.GameWidget;
using NexusMods.App.UI.Controls.LoadoutBadge;
using NexusMods.App.UI.Controls.LoadoutCard;
using NexusMods.App.UI.Overlays.Login;
using NexusMods.App.UI.Pages.LibraryPage.Collections;
using NexusMods.App.UI.Pages.MyLoadouts;
using NexusMods.UI.Sdk.Icons;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ScopedViewStylesTests(AvaloniaApp app)
{
    [Fact]
    public async Task ProfileCardsUseTheProfilePageStylesAcrossReopens()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            for (var visit = 0; visit < 2; visit++)
            {
                var page = new MyLoadoutsView();
                var window = new Window { Content = page, Width = 960, Height = 480 };
                try
                {
                    window.Show();
                    Draw(window);
                    var empty = page.FindControl<EmptyState>("MyLoadoutsEmptyState");
                    Assert.NotNull(empty);
                    Assert.Same(IconValues.Package, empty.Icon);

                    // Exercise the same card types in the page's scope without starting a game scan.
                    var card = new LoadoutCardView();
                    var create = new CreateNewLoadoutCardView();
                    page.Content = new StackPanel { Children = { card, create } };
                    Draw(window);
                    Assert.True(card.IsLoaded);
                    Assert.True(create.IsLoaded);
                    Assert.Equal(200d, card.Width);
                    Assert.Equal(246d, card.Height);
                    Assert.Equal(208d, create.Width);
                    Assert.Equal(246d, create.Height);
                }
                finally
                {
                    window.Close();
                }
            }
        });
    }

    [Fact]
    public async Task GameCollectionAndLoginStylesFollowTheControls()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var game = new GameWidget();
            var collection = new CollectionCardView();
            var login = new NexusLoginOverlayView();
            var badge = new LoadoutBadge();
            var window = new Window
            {
                Content = new StackPanel { Children = { badge, game, collection, login } },
                Width = 960,
                Height = 1024,
            };

            try
            {
                window.Show();
                Draw(window);
                Assert.Equal(20d, badge.Height);
                var border = game.FindControl<Border>("GameWidgetBorder");
                Assert.NotNull(border);
                Assert.True(game.TryFindResource("SurfaceTransparentBrush", out var background));
                Assert.NotNull(background);
                Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(background).Color,
                    Assert.IsAssignableFrom<ISolidColorBrush>(border.Background).Color);
                var tile = collection.FindControl<Border>("CardCollectionBorder");
                Assert.NotNull(tile);
                Assert.Equal(new CornerRadius(4), tile.CornerRadius);
                var url = login.FindControl<SelectableTextBlock>("UrlTextBlock");
                Assert.NotNull(url);
                Assert.True(login.TryFindResource("PrimaryModerateBrush", out var highlight));
                Assert.NotNull(highlight);
                Assert.Equal(Assert.IsAssignableFrom<ISolidColorBrush>(highlight).Color,
                    Assert.IsAssignableFrom<ISolidColorBrush>(url.SelectionBrush).Color);

                badge.Classes.Add("CardSize");
                Draw(window);
                Assert.Equal(36d, badge.Height);
                badge.Classes.Remove("CardSize");
                Draw(window);
                Assert.Equal(20d, badge.Height);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void Draw(Window window)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }
}
