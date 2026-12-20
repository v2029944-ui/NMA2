namespace NexusMods.App.UI.Helpers;

/// <summary>
/// A wrapper that ties the lifetime of an external object with an <see cref="IObservable{T}"/>.
/// This allows an external resource, such as a 'wrapper' or 'adapter' to be disposed when the wrapped observable is disposed.
/// </summary>
/// <remarks>
/// Use this if you want to use an adapter or wrapper around an observable and want to dispose the adapter/wrapper with it.
/// 
/// <code>
/// // Where you normally would return 'observable' but want to wrap it.
/// var adapter = new SomeAdapter(_connection, observable);
/// return new DisposableObservableWrapper(adapter.WrappedObservable(), adapter);
/// </code>
/// </remarks>
/// <typeparam name="T">The type of the elements in the sequence.</typeparam>
public class DisposableObservableWrapper<T>(IObservable<T> source, IDisposable additionalResource) : IObservable<T>, IDisposable
{
    private readonly IObservable<T> _source = source ?? throw new ArgumentNullException(nameof(source));
    private readonly IDisposable _additionalResource = additionalResource ?? throw new ArgumentNullException(nameof(additionalResource));
    private readonly Lock _gate = new();
    private int _registering;
    private bool _closed;

    /// <inheritdoc />
    public IDisposable Subscribe(IObserver<T> observer)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            _registering++;
        }

        try
        {
            // A source may synchronously invoke its observer or close this wrapper.
            // Never run external callbacks while holding the lifetime lock.
            var subscription = _source.Subscribe(observer);
            lock (_gate)
            {
                if (!_closed) return subscription;
            }

            subscription.Dispose();
            throw new ObjectDisposedException(nameof(DisposableObservableWrapper<T>));
        }
        finally
        {
            bool release;
            lock (_gate) release = --_registering == 0 && _closed;
            if (release) ReleaseResources();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            if (_registering != 0) return;
        }

        ReleaseResources();
    }

    private void ReleaseResources()
    {
        try
        {
            _additionalResource.Dispose();
        }
        finally
        {
            if (_source is IDisposable sourceResource && !ReferenceEquals(sourceResource, _additionalResource))
                sourceResource.Dispose();
        }
    }
}
