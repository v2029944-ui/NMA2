using System.Reactive.Disposables;
using System.Reactive.Linq;
using DynamicData;

namespace NexusMods.App.UI.Controls;

// Each grid subscription has its own initial read. A predicate may start another
// query while processing its parent's first batch. Filters can suppress that
// batch entirely, so counting the output batches cannot identify an empty result.
internal sealed class GridSources
{
    private readonly Lock _gate = new();
    private Action? _ready;
    private int _pending = 1;

    internal Action? BeginRead()
    {
        lock (_gate)
        {
            if (_pending == 0) return null;
            _pending++;
        }

        return Complete;
    }

    private void Complete()
    {
        lock (_gate)
        {
            if (--_pending != 0) return;
        }

        Interlocked.Exchange(ref _ready, null)?.Invoke();
    }

    internal static IObservable<IChangeSet<T, TKey>> Observe<T, TKey>(
        Func<GridSources, IObservable<IChangeSet<T, TKey>>> create, IChangeSet<T, TKey> boundary)
        where T : notnull where TKey : notnull =>
        Observable.Create<IChangeSet<T, TKey>>(observer =>
        {
            var snapshot = new GridSources();
            var rows = create(snapshot);
            // Queue the boundary behind the rows on the same dispatcher. Switching
            // the source disposes the pending notification with its old rows.
            var ready = Observable.Create<IChangeSet<T, TKey>>(sink =>
            {
                snapshot._ready = () =>
                {
                    sink.OnNext(boundary);
                    sink.OnCompleted();
                };
                snapshot.Complete();
                return Disposable.Create(() => Interlocked.Exchange(ref snapshot._ready, null));
            });
            return rows.Merge(ready).Subscribe(observer);
        });
}
