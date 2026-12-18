using Avalonia.Media.Imaging;
using JetBrains.Annotations;
using NexusMods.Sdk.Resources;
using R3;

namespace NexusMods.App.UI.Controls;

/// <summary>
/// Component for <see cref="Bitmap"/>.
/// </summary>
[PublicAPI]
public sealed class ImageComponent : AValueComponent<Bitmap>, IItemModelComponent<ImageComponent>, IComparable<ImageComponent>
{
    /// <inheritdoc/>
    public int CompareTo(ImageComponent? other) => other is null ? 1 : 0;

    /// <inheritdoc/>
    public ImageComponent(
        Bitmap initialValue,
        IObservable<Bitmap> valueObservable,
        bool subscribeWhenCreated = false,
        bool observeOutsideUiThread = false) : base(initialValue, valueObservable, subscribeWhenCreated, observeOutsideUiThread) { }

    /// <inheritdoc/>
    public ImageComponent(
        Bitmap initialValue,
        Observable<Bitmap> valueObservable,
        bool subscribeWhenCreated = false,
        bool observeOutsideUiThread = false) : base(initialValue, valueObservable, subscribeWhenCreated, observeOutsideUiThread) { }

    /// <inheritdoc/>
    public ImageComponent(Bitmap value) : base(value) { }

    private IObservable<Bitmap>? _rowImages;
    private IDisposable? _visibleSubscription;

    /// <summary>Image loading is independent of row sorting and filtering. Subscribe only while a row is realized.</summary>
    internal static ImageComponent WhenVisible(Bitmap placeholder, IObservable<Bitmap> images) =>
        new(placeholder) { _rowImages = images };

    internal void SetRowVisible(bool visible)
    {
        if (IsDisposed || _rowImages is null) return;
        if (visible)
            _visibleSubscription ??= _rowImages.OnUI().SubscribeWithErrorLogging(image => Value.Value = image);
        else
        {
            _visibleSubscription?.Dispose();
            _visibleSubscription = null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) SetRowVisible(false);
        base.Dispose(disposing);
    }

    public static ImageComponent FromPipeline<TId>(
        IResourceLoader<TId, Bitmap> pipeline,
        TId id,
        Bitmap initialValue)
        where TId : notnull
    {
        var observable = Observable
            .Return(id)
            .ObserveOnThreadPool()
            .SelectAwait(async (_, cancellationToken) => await pipeline.LoadResourceAsync(id, cancellationToken), configureAwait: false)
            .Select(static resource => resource.Data);

        return new ImageComponent(
            initialValue: initialValue,
            valueObservable: observable
        );
    }
}
