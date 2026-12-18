using Avalonia;
using Avalonia.Media;
using Avalonia.Svg.Skia;

namespace NexusMods.UI.Sdk.Icons;

/// <summary>
/// Each built-in pictogram owns one vector image. Create it on first use, after Avalonia starts.
/// </summary>
internal sealed class PictogramImage(string fileName) : IImage
{
    private readonly Lazy<IImage> _image = new(() => new SvgImage
    {
        Source = SvgSource.Load($"avares://NexusMods.App.UI/Assets/Pictograms/{fileName}"),
    });

    public Size Size => _image.Value.Size;

    public void Draw(DrawingContext context, Rect sourceRect, Rect destRect) =>
        _image.Value.Draw(context, sourceRect, destRect);
}
