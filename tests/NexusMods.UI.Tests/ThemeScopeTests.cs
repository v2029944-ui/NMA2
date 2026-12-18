using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using NexusMods.App.UI.Pages.CollectionDownload;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.App.UI.Pages.Sorting;
using NexusMods.UI.Sdk.Icons;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ThemeScopeTests(AvaloniaApp app)
{
    [Fact]
    public async Task ChangingIconClassUpdatesTheTemplateAndPreservesLocalValues()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var icon = new UnifiedIcon();
            icon.Classes.Add("ArrowLeft");
            var window = new Window { Width = 120, Height = 120, Content = icon };
            try
            {
                window.Show();
                Draw(window);
                Assert.Same(IconValues.ArrowBack, icon.Value);
                Assert.NotNull(icon.Content);

                icon.Classes.Remove("ArrowLeft");
                icon.Classes.Add("ArrowRight");
                Draw(window);
                Assert.Same(IconValues.ArrowForward, icon.Value);
                Assert.NotNull(icon.Content);

                icon.Value = IconValues.AddCircleOutline;
                icon.Classes.Remove("ArrowRight");
                icon.Classes.Add("ArrowLeft");
                Draw(window);
                Assert.Same(IconValues.AddCircleOutline, icon.Value);
                icon.ClearValue(UnifiedIcon.ValueProperty);
                Draw(window);
                Assert.Same(IconValues.ArrowBack, icon.Value);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task SortingHeadersAndCollectionImagesKeepTheirStylesOnReopen()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            for (var pass = 0; pass < 2; pass++)
            {
                Check(new FileConflictsView(), "FileTreeIndexTreeDataGridColumnHeaderTemplate");
                Check(new LoadOrderView(), "LoadOrderIndexTreeDataGridColumnHeaderTemplate");
                Check(new CollectionDownloadView());
                Check(new CollectionLoadoutView());
            }
        });
    }

    private static void Check(UserControl page, string? headerKey = null)
    {
        var window = new Window { Width = 1072, Height = 760, Content = page };
        try
        {
            window.Show();
            Draw(window);
            Assert.True(page.IsLoaded);
            if (headerKey is null)
            {
                var image = page.FindControl<Border>("CollectionImageBorder");
                Assert.NotNull(image);
                Assert.Equal(4d, image.CornerRadius.TopLeft);
                return;
            }

            Assert.True(page.TryFindResource(headerKey, out var header));
            Assert.IsAssignableFrom<IControlTemplate>(header);
            var icon = page.FindControl<UnifiedIcon>("TrophyIcon");
            Assert.NotNull(icon);
            Assert.Equal(20d, icon.Size);
            var grid = page.FindControl<Grid>("MainGrid");
            Assert.NotNull(grid);
            Assert.Equal(12d, grid.Margin.Top);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Draw(Window window)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }
}
