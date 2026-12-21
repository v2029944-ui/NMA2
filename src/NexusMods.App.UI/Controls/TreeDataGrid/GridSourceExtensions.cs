using System.Reactive.Linq;

namespace NexusMods.App.UI.Controls;

internal static class GridSourceExtensions
{
    internal static IObservable<T> TrackSnapshot<T>(this IObservable<T> source, GridSources? snapshot)
    {
        if (snapshot?.BeginRead() is not { } complete) return source;

        // A row can disappear before its nested query has returned.
        void Release() => Interlocked.Exchange(ref complete, null)?.Invoke();
        return source.AfterFirstSnapshot(Release).Finally(Release);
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
