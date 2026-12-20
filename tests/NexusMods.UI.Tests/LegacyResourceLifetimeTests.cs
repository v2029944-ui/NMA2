using NexusMods.App.UI.Helpers;
using NexusMods.Sdk;

namespace NexusMods.UI.Tests;

public sealed class LegacyResourceLifetimeTests
{
    private sealed class Probe(bool fail = false) : IObservable<int>, IDisposable
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);

        public IDisposable Subscribe(IObserver<int> observer) => throw new InvalidOperationException("Subscription reached the source.");

        public void Dispose()
        {
            Interlocked.Increment(ref _count);
            if (fail) throw new IOException("Release failed.");
        }
    }

    [Fact]
    public void ReaddingTheSameInstanceRefreshesItsPositionWithoutReleasingIt()
    {
        var cache = new LightweightLRUCache<int, Probe>(2);
        var first = new Probe();
        var second = new Probe();
        var third = new Probe();
        cache.Add(1, first);
        cache.Add(2, second);
        cache.Add(1, first);
        cache.Add(3, third);
        Assert.True(cache.TryGet(1, out var found));
        Assert.Same(first, found);
        Assert.Equal(0, first.Count);
        Assert.Equal(1, second.Count);
        Assert.False(cache.TryGet(2, out _));
        cache.Add(1, new Probe());
        Assert.Equal(1, first.Count);
        cache.Dispose();
        Assert.Equal(1, third.Count);
        Assert.Equal(1, first.Count);
    }

    [Fact]
    public void DoubleDisposalDropsEntriesAndCompletesDespiteAnOwnerFailure()
    {
        var cache = new LightweightLRUCache<int, Probe>(2);
        var healthy = new Probe();
        var broken = new Probe(fail: true);
        cache.Add(1, healthy);
        cache.Add(2, broken);
        var error = Assert.Throws<IOException>(() => cache.Dispose());
        Assert.Equal("Release failed.", error.Message);
        Assert.Equal(1, healthy.Count);
        Assert.Equal(0, cache.Count);
        Assert.False(cache.TryGet(2, out _));
        cache.Dispose();
        Assert.Equal(1, broken.Count);
        Assert.Equal(1, healthy.Count);
    }

    [Fact]
    public void SharedObserverResourceIsReleasedExactlyOnce()
    {
        var probe = new Probe();
        var wrapper = new DisposableObservableWrapper<int>(probe, probe);
        wrapper.Dispose();
        wrapper.Dispose();
        Assert.Equal(1, probe.Count);
        Assert.Throws<ObjectDisposedException>(() => wrapper.Subscribe(null!));
    }

    [Fact]
    public void AThrowingResourceDoesNotPreventDisposingTheSource()
    {
        var source = new Probe();
        var resource = new Probe(fail: true);
        var wrapper = new DisposableObservableWrapper<int>(source, resource);
        Assert.Throws<IOException>(() => wrapper.Dispose());
        wrapper.Dispose();
        Assert.Equal(1, resource.Count);
        Assert.Equal(1, source.Count);
    }

    [Fact]
    public async Task ConcurrentDisposalsReleaseEachResourceOnlyOnce()
    {
        var source = new Probe();
        var resource = new Probe();
        var wrapper = new DisposableObservableWrapper<int>(source, resource);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workers = Enumerable.Range(0, 32).Select(async _ =>
        {
            await start.Task;
            wrapper.Dispose();
        }).ToArray();
        start.SetResult();
        await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, resource.Count);
        Assert.Equal(1, source.Count);
    }
}
