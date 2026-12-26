using System.Threading.Channels;
using NexusMods.Abstractions.Games;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class SharedArchiveInspectionTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    private sealed record Request<T>(string Key, CancellationToken Token)
    {
        internal TaskCompletionSource<T> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Backend<T>
    {
        private readonly Channel<Request<T>> _requests = Channel.CreateUnbounded<Request<T>>();
        private int _reads;

        internal int Reads => Volatile.Read(ref _reads);
        internal Task<Request<T>> NextAsync() => _requests.Reader.ReadAsync().AsTask().WaitAsync(Deadline);

        internal async Task<T> ReadAsync(string key, CancellationToken token)
        {
            var request = new Request<T>(key, token);
            Interlocked.Increment(ref _reads);
            if (!_requests.Writer.TryWrite(request)) throw new InvalidOperationException();
            try
            {
                // A dismissed reader may still finish an OS operation, including with an error.
                return await request.Reply.Task.WaitAsync(Deadline);
            }
            finally
            {
                request.Finished.SetResult();
            }
        }
    }

    private sealed class Source : GameArchiveSource
    {
        internal Backend<ArchiveInspection> Inspector { get; } = new();

        protected override Task<ArchiveInspection> InspectAsync(string path, CancellationToken cancellationToken) =>
            Inspector.ReadAsync(path, cancellationToken);
    }

    private static ArchiveInspection Report(string label) => new()
    {
        Name = label,
        Status = "inspected",
        Complete = true,
        ReasonCode = "complete",
    };

    private static async Task CancelledAsync(Task read, CancellationToken token)
    {
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(Deadline));
        Assert.Equal(token, failure.CancellationToken);
    }

    [Fact]
    public async Task TwoTabsShareThePendingScanButAnExplicitReopenChecksTheFileAgain()
    {
        var source = new Source();
        using var cancel = new CancellationTokenSource();
        var left = source.ReadAsync("A", 5, cancel.Token);
        var pending = await source.Inspector.NextAsync();
        var right = source.ReadAsync("A", 5, CancellationToken.None);
        cancel.Cancel();
        await CancelledAsync(left, cancel.Token);
        Assert.False(pending.Token.IsCancellationRequested);
        Assert.False(right.IsCompleted);
        var accepted = Report("before");
        pending.Reply.SetResult(accepted);
        Assert.Same(accepted, await right.WaitAsync(Deadline));
        Assert.Equal(1, source.Inspector.Reads);

        var reopened = source.ReadAsync("A", 5, CancellationToken.None);
        var fresh = await source.Inspector.NextAsync();
        Assert.NotEqual(pending.Token, fresh.Token);
        var replacement = Report("after");
        fresh.Reply.SetResult(replacement);
        Assert.Same(replacement, await reopened.WaitAsync(Deadline));
        Assert.NotEqual(accepted.Id, replacement.Id);
        Assert.Equal(2, source.Inspector.Reads);
    }

    [Fact]
    public async Task TheLastTabRevokesTheOldScanBeforeItsLateAnswer()
    {
        var source = new Source();
        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var one = source.ReadAsync("A", 1, first.Token);
        var pending = await source.Inspector.NextAsync();
        var two = source.ReadAsync("A", 1, second.Token);
        first.Cancel();
        await CancelledAsync(one, first.Token);
        Assert.False(pending.Token.IsCancellationRequested);
        second.Cancel();
        await CancelledAsync(two, second.Token);
        Assert.True(pending.Token.IsCancellationRequested);

        var returned = source.ReadAsync("A", 1, CancellationToken.None);
        var active = await source.Inspector.NextAsync();
        pending.Reply.SetResult(Report("stale"));
        await pending.Finished.Task.WaitAsync(Deadline);
        var joining = source.ReadAsync("A", 1, CancellationToken.None);
        Assert.False(returned.IsCompleted);
        Assert.False(active.Token.IsCancellationRequested);
        var current = Report("current");
        active.Reply.SetResult(current);
        Assert.Same(current, await returned.WaitAsync(Deadline));
        Assert.Same(current, await joining.WaitAsync(Deadline));
        Assert.Equal(2, source.Inspector.Reads);
    }

    [Fact]
    public async Task AnImmediateReopenDuringTheFinalCancellationCannotJoinAnAbandonedRequest()
    {
        var source = new Source();
        using var stop = new CancellationTokenSource();
        var original = source.ReadAsync("same", 1, stop.Token);
        var old = await source.Inspector.NextAsync();
        Task<ArchiveInspection>? reopen = null;
        // Cancellation callbacks run last-in first-out, before the original waiter releases its claim.
        using var registration = stop.Token.Register(() => reopen = source.ReadAsync("same", 1, CancellationToken.None));
        stop.Cancel();
        await CancelledAsync(original, stop.Token);
        Assert.NotNull(reopen);
        var revoked = old.Token.IsCancellationRequested;
        old.Reply.SetResult(Report("obsolete"));
        await old.Finished.Task.WaitAsync(Deadline);
        Assert.True(revoked);
        var current = await source.Inspector.NextAsync();
        Assert.False(current.Token.IsCancellationRequested);
        Assert.NotEqual(old.Token, current.Token);
        var result = Report("fresh");
        current.Reply.SetResult(result);
        Assert.Same(result, await reopen.WaitAsync(Deadline));
        Assert.Equal(2, source.Inspector.Reads);
    }

    [Fact]
    public async Task IdenticalPathsWithDifferentRevisionsAndDifferentGamesStayIndependent()
    {
        var first = new Source();
        var other = new Source();
        var past = first.ReadAsync("A", 8, CancellationToken.None);
        var previous = await first.Inspector.NextAsync();
        var now = first.ReadAsync("A", 9, CancellationToken.None);
        var current = await first.Inspector.NextAsync();
        var concurrent = other.ReadAsync("A", 9, CancellationToken.None);
        var foreign = await other.Inspector.NextAsync();
        var same = first.ReadAsync("A", 9, CancellationToken.None);
        Assert.NotEqual(previous.Token, current.Token);
        Assert.NotEqual(foreign.Token, current.Token);
        var latest = Report("9");
        var another = Report("other");
        var older = Report("8");
        current.Reply.SetResult(latest);
        Assert.Same(latest, await now.WaitAsync(Deadline));
        Assert.Same(latest, await same.WaitAsync(Deadline));
        Assert.False(past.IsCompleted);
        Assert.False(concurrent.IsCompleted);
        foreign.Reply.SetResult(another);
        previous.Reply.SetResult(older);
        Assert.Same(another, await concurrent.WaitAsync(Deadline));
        Assert.Same(older, await past.WaitAsync(Deadline));
        Assert.Equal(2, first.Inspector.Reads);
        Assert.Equal(1, other.Inspector.Reads);
    }

    [Fact]
    public Task ReturningToAnArchiveRejectsOldSuccessBeforeOldFailure() => ReturnAsync(errorFirst: false);

    [Fact]
    public Task ReturningToAnArchiveRejectsOldFailureBeforeOldSuccess() => ReturnAsync(errorFirst: true);

    private static async Task ReturnAsync(bool errorFirst)
    {
        var source = new Source();
        using var stopA = new CancellationTokenSource();
        using var stopB = new CancellationTokenSource();
        var first = source.ReadAsync("A", 43, stopA.Token);
        var oldA = await source.Inspector.NextAsync();
        var middle = source.ReadAsync("B", 43, stopB.Token);
        var oldB = await source.Inspector.NextAsync();
        Assert.Equal("A", oldA.Key);
        Assert.Equal("B", oldB.Key);
        stopA.Cancel();
        stopB.Cancel();
        await CancelledAsync(first, stopA.Token);
        await CancelledAsync(middle, stopB.Token);
        var last = source.ReadAsync("A", 43, CancellationToken.None);
        var active = await source.Inspector.NextAsync();
        Assert.True(oldA.Token.IsCancellationRequested);
        Assert.True(oldB.Token.IsCancellationRequested);
        Assert.False(active.Token.IsCancellationRequested);

        var early = errorFirst ? oldB : oldA;
        var late = errorFirst ? oldA : oldB;
        if (errorFirst) early.Reply.SetException(new IOException("old"));
        else early.Reply.SetResult(Report("old"));
        await early.Finished.Task.WaitAsync(Deadline);
        Assert.False(last.IsCompleted);
        var expected = Report("live");
        active.Reply.SetResult(expected);
        Assert.Same(expected, await last.WaitAsync(Deadline));
        if (errorFirst) late.Reply.SetResult(Report("late"));
        else late.Reply.SetException(new IOException("late"));
        await late.Finished.Task.WaitAsync(Deadline);
        Assert.Same(expected, await last.WaitAsync(Deadline));
        Assert.Equal(3, source.Inspector.Reads);
    }

    [Fact]
    public async Task BothReadersObserveTheErrorAndARepeatStartsAFreshInspection()
    {
        var source = new Source();
        var one = source.ReadAsync("archive", 2, CancellationToken.None);
        var pending = await source.Inspector.NextAsync();
        var two = source.ReadAsync("archive", 2, CancellationToken.None);
        var failure = new IOException("unavailable");
        pending.Reply.SetException(failure);
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => one.WaitAsync(Deadline)));
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => two.WaitAsync(Deadline)));
        var retry = source.ReadAsync("archive", 2, CancellationToken.None);
        var latest = await source.Inspector.NextAsync();
        var result = Report("recovered");
        latest.Reply.SetResult(result);
        Assert.Same(result, await retry.WaitAsync(Deadline));
        Assert.Equal(2, source.Inspector.Reads);
    }

    [Fact]
    public async Task CancellationBeforeReadingStartsNeitherAnInspectionNorACover()
    {
        var source = new Source();
        var pictures = new Backend<ReadOnlyMemory<byte>>();
        var cover = new ArchiveCover("item.png", token => new(pictures.ReadAsync("picture", token)));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await CancelledAsync(source.ReadAsync("A", 1, stop.Token), stop.Token);
        await CancelledAsync(cover.ReadAsync(stop.Token), stop.Token);
        Assert.Equal(0, source.Inspector.Reads);
        Assert.Equal(0, pictures.Reads);
    }

    [Fact]
    public async Task EqualCoverNamesFromTwoInspectionsDoNotShareBytesOrLifetime()
    {
        var pictures = new Backend<ReadOnlyMemory<byte>>();
        var first = new ArchiveCover("cover.png", token => new(pictures.ReadAsync("old", token)));
        var next = new ArchiveCover("cover.png", token => new(pictures.ReadAsync("new", token)));
        Assert.Equal(first.Name, next.Name);
        using var stop = new CancellationTokenSource();
        var one = first.ReadAsync(stop.Token);
        var pending = await pictures.NextAsync();
        var two = first.ReadAsync(CancellationToken.None);
        var fresh = next.ReadAsync(CancellationToken.None);
        var replacement = await pictures.NextAsync();
        Assert.Equal("old", pending.Key);
        Assert.Equal("new", replacement.Key);
        stop.Cancel();
        await CancelledAsync(one, stop.Token);
        Assert.False(pending.Token.IsCancellationRequested);
        Assert.False(replacement.Token.IsCancellationRequested);
        replacement.Reply.SetResult("new"u8.ToArray());
        Assert.Equal("new"u8.ToArray(), (await fresh.WaitAsync(Deadline)).ToArray());
        Assert.False(two.IsCompleted);
        pending.Reply.SetResult("old"u8.ToArray());
        Assert.Equal("old"u8.ToArray(), (await two.WaitAsync(Deadline)).ToArray());
        Assert.Equal(2, pictures.Reads);
    }

    [Fact]
    public async Task CoverRetryAfterLastDepartureAndAnErrorRechecksTheImageEachTime()
    {
        var pictures = new Backend<ReadOnlyMemory<byte>>();
        var cover = new ArchiveCover("image.png", token => new(pictures.ReadAsync("image", token)));
        using var stop = new CancellationTokenSource();
        var abandoned = cover.ReadAsync(stop.Token);
        var old = await pictures.NextAsync();
        stop.Cancel();
        await CancelledAsync(abandoned, stop.Token);
        Assert.True(old.Token.IsCancellationRequested);
        var failed = cover.ReadAsync(CancellationToken.None);
        var attempt = await pictures.NextAsync();
        old.Reply.SetResult("stale"u8.ToArray());
        await old.Finished.Task.WaitAsync(Deadline);
        Assert.False(failed.IsCompleted);
        attempt.Reply.SetException(new IOException("bad image"));
        await Assert.ThrowsAsync<IOException>(() => failed.WaitAsync(Deadline));

        var success = cover.ReadAsync(CancellationToken.None);
        (await pictures.NextAsync()).Reply.SetResult("fresh"u8.ToArray());
        Assert.Equal("fresh"u8.ToArray(), (await success.WaitAsync(Deadline)).ToArray());
        var repeated = cover.ReadAsync(CancellationToken.None);
        (await pictures.NextAsync()).Reply.SetResult("again"u8.ToArray());
        Assert.Equal("again"u8.ToArray(), (await repeated.WaitAsync(Deadline)).ToArray());
        Assert.Equal(4, pictures.Reads);
    }
}
