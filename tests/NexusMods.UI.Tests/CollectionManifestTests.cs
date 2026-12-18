using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using NexusMods.Abstractions.Collections.Json;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI.Pages;

namespace NexusMods.UI.Tests;

public sealed class CollectionManifestTests
{
    private static CollectionRoot Sample() => new()
    {
        Info = new CollectionInfo { Name = "Проверка", DomainName = GameDomain.From("cyberpunk2077") },
    };

    [Fact]
    public async Task RowsShareOneReadIncludingLateSubscribers()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var content = new TaskCompletionSource<CollectionRoot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var shared = CollectionManifest.Observe(async token =>
        {
            Interlocked.Increment(ref reads);
            return await content.Task.WaitAsync(token);
        });

        var rows = Enumerable.Range(0, 20).Select(_ => shared.SingleAsync().ToTask(limit.Token)).ToArray();
        var root = Sample();
        content.SetResult(root);
        Assert.All(await Task.WhenAll(rows), value => Assert.Same(root, value));
        Assert.Same(root, await shared.SingleAsync().ToTask(limit.Token));
        Assert.Equal(1, Volatile.Read(ref reads));
    }

    [Fact]
    public async Task ClosingTheLastRowCancelsPendingReadAndReopeningRetries()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var root = Sample();
        var observable = CollectionManifest.Observe(async token =>
        {
            if (Interlocked.Increment(ref reads) > 1) return root;
            using var registration = token.Register(() => stopped.TrySetResult());
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return root;
        });

        using var first = observable.Subscribe();
        using var second = observable.Subscribe();
        await started.Task.WaitAsync(limit.Token);
        first.Dispose();
        Assert.False(stopped.Task.IsCompleted);
        second.Dispose();
        await stopped.Task.WaitAsync(limit.Token);
        Assert.Same(root, await observable.SingleAsync().ToTask(limit.Token));
        Assert.Equal(2, Volatile.Read(ref reads));
    }

    [Fact]
    public async Task MissingDescriptorHasNoVersionData()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var shared = CollectionManifest.Observe(_ => throw new FileNotFoundException("collection.json"));
        Assert.Empty(await shared.ToList().ToTask(limit.Token));
    }
}
