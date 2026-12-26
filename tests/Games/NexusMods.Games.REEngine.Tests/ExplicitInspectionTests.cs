using NexusMods.Abstractions.Games;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NSubstitute;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class ExplicitInspectionTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    private sealed class ControlledSession() : GamePreviewSession(new GamePreview(GameId.From("game.inspect"), "Game",
        Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>()))
    {
        public TaskCompletionSource<CancellationToken> First { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<CancellationToken> Second { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Earlier { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Later { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
            CancellationToken cancellationToken)
        {
            (generation == 1 ? First : Second).SetResult(cancellationToken);
            var label = await (generation == 1 ? Earlier : Later).Task.WaitAsync(Deadline);
            return new Observation(new GameInspection(DateTimeOffset.UnixEpoch, ["A"], "A", label, "1", [], [], []), "A");
        }
    }

    [Fact]
    public Task ExplicitRefreshSupersedesASharedReadEvenWhenOldFailureArrivesLast() => RefreshAsync(false);

    [Fact]
    public Task ExplicitRefreshSupersedesASharedReadEvenWhenOldSuccessArrivesFirst() => RefreshAsync(true);

    private static async Task RefreshAsync(bool oldFirst)
    {
        var session = new ControlledSession();
        using var first = session.Observe(() => { });
        var oldRead = session.CheckAsync();
        var oldToken = await session.First.Task.WaitAsync(Deadline);
        using var other = session.Observe(() => { });
        await session.CheckAsync().WaitAsync(Deadline);
        Assert.Equal(1, session.State.Generation);
        var refresh = session.CheckAsync(force: true);
        Assert.True(oldToken.IsCancellationRequested);
        var currentToken = await session.Second.Task.WaitAsync(Deadline);
        Assert.False(currentToken.IsCancellationRequested);
        Assert.Equal(2, session.State.Generation);
        if (oldFirst)
        {
            session.Earlier.SetResult("stale");
            await oldRead.WaitAsync(Deadline);
            Assert.True(session.State.Reading);
            Assert.Null(session.State.Result);
            Assert.Null(session.State.Message);
        }

        session.Later.SetResult("current");
        await refresh.WaitAsync(Deadline);
        Assert.Equal("current", session.State.Result?.Status);
        if (!oldFirst)
        {
            session.Earlier.SetException(new IOException("unrelated"));
            await oldRead.WaitAsync(Deadline);
        }

        Assert.Equal(2, session.State.Generation);
        Assert.False(session.State.Reading);
        Assert.Equal("current", session.State.Result?.Status);
        Assert.Empty(session.State.History);
        Assert.Null(session.State.Message);
        Assert.False(currentToken.IsCancellationRequested);
    }
}
