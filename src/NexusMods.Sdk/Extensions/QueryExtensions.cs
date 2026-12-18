using System.Reactive.Linq;
using DynamicData;
using NexusMods.HyperDuck;

namespace NexusMods.Sdk;

public static class QueryExtensions
{
    /// <summary>
    /// Own a live query and its result cache for the lifetime of one subscription.
    /// HyperDuck 0.28.2 Query.Observe disposes its cache but leaves the query registered.
    /// </summary>
    public static IObservable<IChangeSet<T, TKey>> ObserveWhileSubscribed<T, TKey>(
        this Query<T> query, Func<T, TKey> keySelector)
        where T : notnull
        where TKey : notnull
    {
        // Unsubscribe from the results before unregistering the query, then release the cache.
        return Observable.Using(
            () => new SourceCache<T, TKey>(keySelector),
            cache => Observable.Using(
                () => query.ObserveInto(cache),
                _ => cache.Connect()));
    }
}
