using System.Collections.Concurrent;
using System.Threading.Channels;
using NexusMods.Abstractions.Games;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Localization;
using NSubstitute;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class GamePreviewSessionTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    private sealed record Read(string? Root, long Generation, GameInspection? Previous, CancellationToken Token)
    {
        public TaskCompletionSource<(GameInspection Report, string? Key)> Reply { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Return(GameInspection result, string? key) => Reply.SetResult((result, key));
    }

    private sealed class Session() : GamePreviewSession(new GamePreview(GameId.From("example.preview"), "Example",
        Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>()))
    {
        private readonly Channel<Read> _requests = Channel.CreateUnbounded<Read>();
        private int _count;

        public int Reads => Volatile.Read(ref _count);
        public Task<Read> NextAsync() => _requests.Reader.ReadAsync().AsTask().WaitAsync(Deadline);

        protected override async Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
            CancellationToken cancellationToken)
        {
            var read = new Read(root, generation, previous?.Report, cancellationToken);
            Interlocked.Increment(ref _count);
            if (!_requests.Writer.TryWrite(read)) throw new InvalidOperationException("Unexpected channel closure");

            // The reader deliberately ignores cancellation. A superseded request can still finish or fail.
            var response = await read.Reply.Task.WaitAsync(Deadline);
            return new Observation(response.Report, response.Key);
        }
    }

    private static GameInspection Report(string? selected, string version, int second) =>
        new(DateTimeOffset.UnixEpoch.AddSeconds(second), ["A", "B"], selected, "preview", version,
            [new InspectionFact("script", "unknown")], [new InspectionFact("mode", "unknown")], []);

    private static async Task PublishAsync(Session session, GameInspection result, string? key)
    {
        var operation = session.CheckAsync(result.Selected, force: true);
        var read = await session.NextAsync();
        Assert.Equal(result.Selected, read.Root);
        Assert.Equal(read.Generation, session.State.Generation);
        AssertReading(session.State);
        read.Return(result, key);
        await operation.WaitAsync(Deadline);
        Assert.False(session.State.Reading);
        Assert.Null(session.State.Message);
        Assert.Equal(result, session.State.Result);
    }

    private static void AssertReading(InspectionState state)
    {
        Assert.True(state.Reading);
        Assert.Null(state.Result);
        Assert.Null(state.Message);
        Assert.Empty(state.History);
    }

    [Fact]
    public async Task TwoObserversShareOneReadAndReopeningTheResultNeedsNoNewScan()
    {
        var session = new Session();
        var first = new ConcurrentQueue<InspectionState>();
        var second = new ConcurrentQueue<InspectionState>();
        using var left = session.Observe(() => first.Enqueue(session.State));
        using var right = session.Observe(() => second.Enqueue(session.State));
        Assert.Equal(0, session.Reads);
        var owner = session.CheckAsync();
        var read = await session.NextAsync();
        var joined = session.CheckAsync();
        var generation = session.State.Generation;
        Assert.Equal(read.Generation, generation);
        AssertReading(Assert.Single(first));
        AssertReading(Assert.Single(second));
        left.Dispose();
        Assert.False(read.Token.IsCancellationRequested);
        var result = Report("A", "v1", 1);
        read.Return(result, "id-a");
        await Task.WhenAll(owner, joined).WaitAsync(Deadline);
        Assert.Equal(1, session.Reads);
        Assert.Single(first);
        Assert.Collection(second, AssertReading, state => Assert.Equal(result, state.Result));

        right.Dispose();
        using var reopened = session.Observe(() => first.Enqueue(session.State));
        await session.CheckAsync().WaitAsync(Deadline);
        Assert.Equal(1, session.Reads);
        Assert.Equal(generation, session.State.Generation);
        Assert.Equal(result, session.State.Result);
        Assert.Single(first);
    }

    [Fact]
    public async Task LastObserverLeavingDuringRefreshInvalidatesTheOldReadOnRapidReturn()
    {
        var session = new Session();
        using var observer = session.Observe(() => { });
        var stable = Report("A", "v1", 1);
        await PublishAsync(session, stable, "id-a");
        var refresh = session.CheckAsync(force: true);
        var abandoned = await session.NextAsync();
        AssertReading(session.State);
        observer.Dispose();
        Assert.True(abandoned.Token.IsCancellationRequested);
        Assert.False(session.State.Reading);
        Assert.Null(session.State.Result);
        Assert.Null(session.State.Message);

        var events = new ConcurrentQueue<InspectionState>();
        using var returned = session.Observe(() => events.Enqueue(session.State));
        var current = session.CheckAsync();
        var resumed = await session.NextAsync();
        Assert.True(resumed.Generation > abandoned.Generation);
        Assert.Equal(stable, resumed.Previous);
        abandoned.Return(Report("A", "abandoned", 2), "id-a");
        await refresh.WaitAsync(Deadline);
        AssertReading(Assert.Single(events));
        var latest = Report("A", "v2", 3);
        resumed.Return(latest, "id-a");
        await current.WaitAsync(Deadline);
        Assert.Equal(latest, session.State.Result);
        Assert.Equal(3, session.Reads);
        Assert.Equal(new InspectionChange(latest.CheckedAt, UiText.Version, "v1", "v2"), Assert.Single(session.State.History));
    }

    [Fact]
    public Task ChangingInstallationRejectsOldResultBeforeNewResult() => ChangeInstallationAsync(oldFirst: true);

    [Fact]
    public Task ChangingInstallationRejectsOldResultAfterNewResult() => ChangeInstallationAsync(oldFirst: false);

    private static async Task ChangeInstallationAsync(bool oldFirst)
    {
        var session = new Session();
        var events = new ConcurrentQueue<InspectionState>();
        using var observer = session.Observe(() => events.Enqueue(session.State));
        var old = session.CheckAsync("A");
        var a = await session.NextAsync();
        var current = session.CheckAsync("B");
        var b = await session.NextAsync();
        Assert.Equal("A", a.Root);
        Assert.Equal("B", b.Root);
        Assert.True(b.Generation > a.Generation);
        Assert.True(a.Token.IsCancellationRequested);
        Assert.False(b.Token.IsCancellationRequested);
        var chosen = Report("B", "new", 2);
        if (oldFirst)
        {
            a.Return(Report("A", "late", 1), "id-a");
            await old.WaitAsync(Deadline);
            AssertReading(session.State);
            Assert.Equal(b.Generation, session.State.Generation);
        }

        b.Return(chosen, "id-b");
        await current.WaitAsync(Deadline);
        if (!oldFirst)
        {
            a.Return(Report("A", "late", 1), "id-a");
            await old.WaitAsync(Deadline);
        }

        Assert.Collection(events, AssertReading, AssertReading, state => Assert.Equal(chosen, state.Result));
        Assert.Equal(chosen, session.State.Result);
        Assert.Equal(b.Generation, session.State.Generation);
        Assert.Empty(session.State.History);
        Assert.Null(session.State.Message);
    }

    [Fact]
    public Task ReturningToTheSameRootRejectsAStaleSuccessThenAnError() => ReturnAsync(errorFirst: false);

    [Fact]
    public Task ReturningToTheSameRootRejectsALateErrorThenAStaleSuccess() => ReturnAsync(errorFirst: true);

    private static async Task ReturnAsync(bool errorFirst)
    {
        var session = new Session();
        var events = new ConcurrentQueue<InspectionState>();
        using var observer = session.Observe(() => events.Enqueue(session.State));
        var first = session.CheckAsync("A");
        var a = await session.NextAsync();
        var middle = session.CheckAsync("B");
        var b = await session.NextAsync();
        var last = session.CheckAsync("A");
        var again = await session.NextAsync();
        Assert.True(a.Token.IsCancellationRequested);
        Assert.True(b.Token.IsCancellationRequested);
        Assert.False(again.Token.IsCancellationRequested);
        Assert.True(again.Generation > b.Generation && b.Generation > a.Generation);

        async Task FailAsync()
        {
            b.Reply.SetException(new IOException("private sample"));
            await middle.WaitAsync(Deadline);
        }

        async Task CompleteOldAsync()
        {
            a.Return(Report("A", "old", 1), "id-a");
            await first.WaitAsync(Deadline);
        }

        if (errorFirst) await FailAsync();
        else await CompleteOldAsync();
        AssertReading(session.State);
        var accepted = Report("A", "current", 3);
        again.Return(accepted, "id-a");
        await last.WaitAsync(Deadline);
        if (errorFirst) await CompleteOldAsync();
        else await FailAsync();
        Assert.Collection(events, AssertReading, AssertReading, AssertReading, state => Assert.Equal(accepted, state.Result));
        Assert.Equal(accepted, session.State.Result);
        Assert.Equal(again.Generation, session.State.Generation);
        Assert.Null(session.State.Message);
        Assert.Empty(session.State.History);
    }

    [Fact]
    public async Task ExplicitCancellationDoesNotReplayResultsOrCancelTheNextRead()
    {
        var session = new Session();
        using var observer = session.Observe(() => { });
        await PublishAsync(session, Report("A", "v1", 1), "id-a");
        await PublishAsync(session, Report("A", "v2", 2), "id-a");
        var changes = session.State.History.ToArray();
        Assert.Single(changes);
        var refresh = session.CheckAsync(force: true);
        var pending = await session.NextAsync();
        session.Cancel();
        Assert.True(pending.Token.IsCancellationRequested);
        Assert.False(session.State.Reading);
        Assert.Equal(UiText.Cancelled, session.State.Message);
        Assert.Null(session.State.Result);
        Assert.Empty(session.State.History);

        var retry = session.CheckAsync();
        var fresh = await session.NextAsync();
        pending.Reply.SetCanceled(pending.Token);
        await refresh.WaitAsync(Deadline);
        AssertReading(session.State);
        Assert.False(fresh.Token.IsCancellationRequested);
        fresh.Return(Report("A", "v2", 3), "id-a");
        await retry.WaitAsync(Deadline);
        Assert.Equal(changes, session.State.History.ToArray());
        Assert.Equal("v2", session.State.Result?.Version);
        Assert.Null(session.State.Message);
    }

    [Fact]
    public async Task ReaderSideCancellationAndStorageFailureReleaseTheRequestAndRedactDetails()
    {
        var session = new Session();
        using var observer = session.Observe(() => { });
        await PublishAsync(session, Report("A", "v1", 1), "id-a");
        await PublishAsync(session, Report("A", "v2", 2), "id-a");
        var baseline = Assert.Single(session.State.History);
        var interrupted = session.CheckAsync(force: true);
        var read = await session.NextAsync();
        Assert.False(read.Token.IsCancellationRequested);
        read.Reply.SetCanceled();
        await interrupted.WaitAsync(Deadline);
        Assert.False(session.State.Reading);
        Assert.Equal(UiText.InspectUnavailable, session.State.Message);
        Assert.Null(session.State.Result);
        Assert.Empty(session.State.History);

        var retry = session.CheckAsync();
        var failed = await session.NextAsync();
        failed.Reply.SetException(new IOException("do not display this path"));
        await retry.WaitAsync(Deadline);
        Assert.False(session.State.Reading);
        Assert.Equal(UiText.InspectUnavailable, session.State.Message);
        Assert.Null(session.State.Result);
        Assert.Empty(session.State.History);
        var final = session.CheckAsync();
        var recovered = await session.NextAsync();
        recovered.Return(Report("A", "v2", 3), "id-a");
        await final.WaitAsync(Deadline);
        Assert.Equal(5, session.Reads);
        Assert.Equal("v2", session.State.Result?.Version);
        Assert.Null(session.State.Message);
        Assert.Equal(baseline, Assert.Single(session.State.History));
    }

    [Fact]
    public async Task HistoryFollowsThePhysicalInstallationAndNeverLeaksIntoAnEmptySelection()
    {
        var session = new Session();
        using var observer = session.Observe(() => { });
        await PublishAsync(session, Report("A", "v1", 1), "id-a");
        var changed = Report("A", "v2", 2);
        await PublishAsync(session, changed, "id-a");
        var entry = new InspectionChange(changed.CheckedAt, UiText.Version, "v1", "v2");
        Assert.Equal(entry, Assert.Single(session.State.History));

        await PublishAsync(session, Report("B", "v4", 3), "id-b");
        Assert.Empty(session.State.History);
        await PublishAsync(session, Report("B", "v5", 4), "id-b");
        Assert.Equal("v4", Assert.Single(session.State.History).Previous);
        await PublishAsync(session, Report("A", "v6", 5), "replacement-at-a");
        Assert.Empty(session.State.History);
        await PublishAsync(session, Report(null, "unknown", 6), null);
        Assert.Empty(session.State.History);
        var restored = Report("A", "v2", 7);
        await PublishAsync(session, restored, "id-a");
        Assert.Equal(entry, Assert.Single(session.State.History));
        Assert.Equal(restored.CheckedAt, session.State.Result!.CheckedAt);
    }

    [Fact]
    public async Task HistoryRetainsOnlyTheMostRecentThirtyTwoMeaningfulChanges()
    {
        var session = new Session();
        using var observer = session.Observe(() => { });
        for (var i = 0; i <= 36; i++)
            await PublishAsync(session, Report("A", $"v{i}", i), "id-a");
        var expected = Enumerable.Range(5, 32).Reverse().Select(i =>
            new InspectionChange(DateTimeOffset.UnixEpoch.AddSeconds(i), UiText.Version, $"v{i - 1}", $"v{i}")).ToArray();
        Assert.Equal(expected, session.State.History.ToArray());
        await PublishAsync(session, Report("A", "v36", 60), "id-a");
        Assert.Equal(expected, session.State.History.ToArray());
        Assert.Equal(DateTimeOffset.UnixEpoch.AddSeconds(60), session.State.Result!.CheckedAt);
    }

    [Fact]
    public async Task VisitingANinthInstallationEvictsTheLeastRecentlyObservedHistory()
    {
        var session = new Session();
        using var observer = session.Observe(() => { });
        for (var i = 0; i < 8; i++)
            await PublishAsync(session, Report("A", "v1", i), $"root-{i}");
        await PublishAsync(session, Report("A", "v1", 8), "root-0");
        await PublishAsync(session, Report("A", "v1", 9), "root-8");
        var recent = Report("A", "v2", 10);
        await PublishAsync(session, recent, "root-0");
        Assert.Equal(new InspectionChange(recent.CheckedAt, UiText.Version, "v1", "v2"), Assert.Single(session.State.History));
        await PublishAsync(session, Report("A", "v2", 11), "root-1");
        Assert.Empty(session.State.History);
    }
}
