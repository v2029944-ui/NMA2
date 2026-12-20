using NexusMods.App.UI.Helpers;

namespace NexusMods.UI.Tests;

public sealed class SubscriptionCloseTests
{
    private sealed class Resource : IDisposable
    {
        private int _count;
        public int Releases => Volatile.Read(ref _count);
        public void Dispose() => Interlocked.Increment(ref _count);
    }

    private sealed class Source(Action register) : IObservable<int>, IDisposable
    {
        public Resource Owner { get; } = new();
        public Resource Registration { get; } = new();

        public IDisposable Subscribe(IObserver<int> observer)
        {
            register();
            return Registration;
        }

        public void Dispose() => Owner.Dispose();
    }

    private sealed class Sink : IObserver<int>
    {
        public void OnNext(int value) { }
        public void OnCompleted() { }
        public void OnError(Exception error) => throw new InvalidOperationException("Unexpected error.", error);
    }

    [Fact]
    public async Task ClosingDuringRegistrationDefersOwnerDisposalAndReleasesTheLateSubscription()
    {
        using var resume = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resource = new Resource();
        var source = new Source(() =>
        {
            entered.SetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Registration did not resume.");
        });
        var wrapper = new DisposableObservableWrapper<int>(source, resource);
        var subscription = Task.Run(() => wrapper.Subscribe(new Sink()));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        int during;
        try
        {
            wrapper.Dispose();
            wrapper.Dispose();
            during = resource.Releases + source.Owner.Releases;
            Assert.Throws<ObjectDisposedException>(() => wrapper.Subscribe(new Sink()));
        }
        finally
        {
            resume.Set();
        }

        await Assert.ThrowsAsync<ObjectDisposedException>(() => subscription.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, during);
        Assert.Equal(1, source.Registration.Releases);
        Assert.Equal(1, source.Owner.Releases);
        Assert.Equal(1, resource.Releases);
    }

    [Fact]
    public void SynchronousCloseInsideTheSourceDoesNotReturnADeadRegistration()
    {
        var resource = new Resource();
        DisposableObservableWrapper<int>? wrapper = null;
        var source = new Source(() =>
        {
            wrapper!.Dispose();
            Assert.Equal(0, resource.Releases);
        });
        wrapper = new DisposableObservableWrapper<int>(source, resource);
        Assert.Throws<ObjectDisposedException>(() => wrapper.Subscribe(new Sink()));
        wrapper.Dispose();
        Assert.Equal(1, source.Registration.Releases);
        Assert.Equal(1, source.Owner.Releases);
        Assert.Equal(1, resource.Releases);
    }
}
