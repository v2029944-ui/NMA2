using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using NexusMods.UI.Sdk.Icons;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PictogramTests(AvaloniaApp app)
{
    [Fact]
    public async Task EachBuiltInPictogramReusesOnlyItsImageAndPreservesPixels()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            (IconValue value, string file)[] icons =
            [
                (IconValues.PictogramHealth, "health.svg"),
                (IconValues.PictogramGame3D, "game-3d.svg"),
                (IconValues.PictogramBox2, "box2.svg"),
                (IconValues.PictogramSettings, "settings.svg"),
                (IconValues.PictogramCelebrate, "celebrate.svg"),
                (IconValues.PictogramPlaylistAdd, "playlist-add.svg"),
                (IconValues.PictogramCollection3D, "collection-3d.svg"),
                (IconValues.PictogramLibrary, "library.svg"),
                (IconValues.PictogramUpload, "upload.svg"),
                (IconValues.PictogramPremium, "premium.svg"),
                (IconValues.PictogramSuccess, "success.svg"),
                (IconValues.PictogramDownload, "download.svg"),
            ];
            foreach (var (value, file) in icons)
            {
                var path = $"avares://NexusMods.App.UI/Assets/Pictograms/{file}";
                var direct = Assert.IsType<Avalonia.Svg.Skia.Svg>(new UnifiedIcon { Value = new AvaloniaSvg(path) }.Content);
                var first = Assert.IsType<Image>(new UnifiedIcon { Value = value }.Content);
                var second = Assert.IsType<Image>(new UnifiedIcon { Value = value }.Content);
                Assert.NotSame(first, second);
                Assert.NotNull(first.Source);
                Assert.Same(first.Source, second.Source);
                foreach (var dpi in new[] { 96, 120, 144 })
                {
                    var reference = Render(direct, dpi);
                    Assert.Contains(reference, pixel => pixel != 0);
                    Assert.Equal(direct.DesiredSize, Measure(first));
                    Assert.Equal(reference, Render(first, dpi));
                    Assert.Equal(reference, Render(second, dpi));
                }
            }
        });
    }

    private static Size Measure(Control control)
    {
        control.Measure(new Size(56, 56));
        return control.DesiredSize;
    }

    private static byte[] Render(Control control, int dpi)
    {
        var size = new Size(56, 56);
        Measure(control);
        control.Arrange(new Rect(size));
        var pixels = PixelSize.FromSize(size, dpi / 96d);
        using var target = new RenderTargetBitmap(pixels, new Vector(dpi, dpi));
        target.Render(control);
        var data = new byte[pixels.Width * pixels.Height * 4];
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            target.CopyPixels(new PixelRect(pixels), pinned.AddrOfPinnedObject(), data.Length, pixels.Width * 4);
        }
        finally
        {
            pinned.Free();
        }
        return data;
    }
}
