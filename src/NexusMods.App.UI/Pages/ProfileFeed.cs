using System.Reactive.Linq;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.App.UI.Pages;

/// <summary>
/// Share a ref-counted stream only while a profile has readers. When the last page and
/// counter close, the next subscription must start with a new snapshot, even after an error.
/// </summary>
internal sealed class ProfileFeed<T>
{
    private sealed class Session(IObservable<T> changes)
    {
        public readonly IObservable<T> Changes = changes;
        public int Readers;
    }

    private readonly Dictionary<LoadoutId, Session> _active = [];

    public IObservable<T> Observe(LoadoutId profile, Func<IObservable<T>> create) =>
        Observable.Defer(() =>
        {
            Session session;
            lock (_active)
            {
                if (!_active.TryGetValue(profile, out session!))
                    _active.Add(profile, session = new Session(create()));
                session.Readers++;
            }
            return session.Changes.Finally(() =>
            {
                lock (_active)
                    if (--session.Readers == 0) _active.Remove(profile);
            });
        });
}
