using SkiaSharp;

namespace NexusMods.UI.Tests;

/// <summary>Original, small test covers. No network, game assets or account required.</summary>
internal static class VersionArt
{
    public static byte[] Cover(int palette) => Render(palette, 1);
    public static byte[] FullCover(int palette) => Render(palette, 3);

    private static byte[] Render(int palette, int scale)
    {
        SKColor[] colors = palette switch
        {
            0 => [0xff0b163b, 0xff2375ac, 0xff84ffed, 0xff091c31, 0xff12f3ff],
            1 => [0xff371751, 0xffff5484, 0xffffd290, 0xff241a4f, 0xffffb876],
            2 => [0xff081633, 0xff117581, 0xff6fffdc, 0xff0c243b, 0xffe1fff3],
            _ => [0xff3b1a6f, 0xff9264ff, 0xffefadff, 0xff201747, 0xfff8e4ff],
        };
        using var image = new SKBitmap(384 * scale, 216 * scale);
        using var canvas = new SKCanvas(image);
        canvas.Scale(scale);
        using var sky = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(28, 191),
            colors[..3], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { IsAntialias = true, Shader = sky };
        canvas.DrawPaint(paint);
        paint.Shader = null;
        var rng = new Random(322 + palette);
        for (var i = 0; i < 96; i++)
        {
            paint.Color = colors[4].WithAlpha((byte)rng.Next(80, 255));
            canvas.DrawCircle(rng.Next(384), rng.Next(108), rng.Next(2) + 0.4f, paint);
        }
        var x = 248 - palette * 45;
        paint.Color = colors[2].WithAlpha(60);
        canvas.DrawCircle(x, 93, 69, paint);
        paint.Color = colors[2];
        canvas.DrawCircle(x, 93, 54, paint);
        for (var layer = 0; layer < 3; layer++)
        {
            for (var i = 0; i < 384;)
            {
                var width = rng.Next(13, 43);
                var y = (int)(Math.Sin(i * 0.012 + palette) * 24) + 65 + layer * 37 + rng.Next(75);
                paint.Color = colors[3].WithAlpha((byte)(110 + layer * 72));
                if (palette == 2)
                {
                    using var path = new SKPath();
                    path.MoveTo(i - 73, 216);
                    path.LineTo(i, y);
                    path.LineTo(i + 61, 216);
                    path.Close();
                    canvas.DrawPath(path, paint);
                }
                else
                {
                    canvas.DrawRect(i, y, width, 216 - y, paint);
                    canvas.DrawRect(i + 4, y - 22, 2, 22, paint);
                    paint.Color = colors[4].WithAlpha((byte)rng.Next(125, 245));
                    if (layer > 0) canvas.DrawRect(i + width - 3, y + 1, 3, 54, paint);
                    for (var j = y + 6; j < 216; j += 8)
                        if (rng.Next(3) != 0) canvas.DrawRect(i + 4, j, rng.Next(3, width - 7), 2, paint);
                }
                i += width;
            }
        }
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
