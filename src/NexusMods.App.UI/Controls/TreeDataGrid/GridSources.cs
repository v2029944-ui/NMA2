using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using DynamicData;

namespace NexusMods.App.UI.Controls;

// Each grid subscription has its own initial read. A predicate may start another
// query while processing its parent's first batch. Filters can suppress that
// batch entirely, so counting the output batches cannot identify an empty result.
internal sealed class GridSources
{
    private readonly AsyncSubject<bool> _ready = new();
    private int _pending = 1;

    internal Action? BeginRead()
    {
        lock (_ready)
        {
            if (_pending == 0) return null;
            _pending++;
        }

        return Complete;
    }

    private void Complete()
    {
        lock (_ready)
        {
            if (--_pending != 0) return;
        }

        _ready.OnNext(true);
        _ready.OnCompleted();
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
            var ready = snapshot._ready.Select(_ => boundary);
            var subscription = rows.Merge(ready).Subscribe(observer);
            snapshot.Complete();
            return subscription;
        });
}

internal static class GridSourceExtensions
{
    internal static IObservable<T> TrackSnapshot<T>(this IObservable<T> source, GridSources? snapshot)
    {
        if (snapshot?.BeginRead() is not { } complete) return source;

        // A row can disappear before its nested query has returned.
        var release = Disposable.Create(complete);
        return source.AfterFirstSnapshot(release.Dispose).Finally(release.Dispose);
    }

    internal static IObservable<T> AfterFirstSnapshot<T>(this IObservable<T> source, Action loaded) =>
        Observable.Create<T>(observer =>
        {
            var first = true;
            return source.Subscribe(batch =>
            {
                observer.OnNext(batch);
                if (!first) return;
                first = false;
                loaded();
            }, observer.OnError, observer.OnCompleted);
        });
}
