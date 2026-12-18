using System.Collections.Concurrent;
using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.DataModel.Diagnostics;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.DataModel.Tests;

public class DiagnosticMonitorTests
{
    private static readonly LoadoutId Profile = LoadoutId.From(EntityId.From(4567));
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Theory]
    [InlineData(DiagnosticStatus.Cancelled)]
    [InlineData(DiagnosticStatus.Failed)]
    [InlineData(DiagnosticStatus.Missing)]
    public async Task OnlyASuccessfulRetryCanProduceACleanResult(DiagnosticStatus outcome)
    {
        var attempts = 0;
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var revisions = new Subject<Unit>();
        using var monitor = new DiagnosticMonitor(_ => revisions.StartWith(Unit.Default), async (_, token) =>
        {
            if (Interlocked.Increment(ref attempts) != 1) return [];
            await finish.Task.WaitAsync(token);
            return outcome switch
            {
                DiagnosticStatus.Cancelled => throw new OperationCanceledException(),
                DiagnosticStatus.Failed => throw new IOException("fixture"),
                DiagnosticStatus.Missing => null,
                _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
            };
        }, NullLogger.Instance);
        var observed = new ConcurrentQueue<DiagnosticCheck>();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = monitor.Observe(Profile).Subscribe(check =>
        {
            observed.Enqueue(check);
            if (check.Status == outcome) ended.TrySetResult();
            if (check.IsHealthy) retry.TrySetResult();
        });
        Assert.Contains(observed, check => check.Status == DiagnosticStatus.Running);
        Assert.DoesNotContain(observed, check => check.IsHealthy);
        finish.SetResult();
        await ended.Task.WaitAsync(Timeout);
        Assert.DoesNotContain(observed, check => check.IsHealthy);
        monitor.Retry(Profile);
        await retry.Task.WaitAsync(Timeout);
        Assert.Equal(2, attempts);
        Assert.Equal(DiagnosticStatus.Succeeded, observed.Last().Status);
    }

    [Fact]
    public async Task ARevisionInvalidatesSuccessImmediatelyAndCancelsOlderWorkForAllSubscribers()
    {
        var calls = 0;
        var stale = new TaskCompletionSource<Diagnostic[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var removed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var revisions = new Subject<Unit>();
        using var monitor = new DiagnosticMonitor(_ => revisions.StartWith(Unit.Default), async (_, token) =>
        {
            switch (Interlocked.Increment(ref calls))
            {
                case 1: return [];
                case 2:
                    using (token.Register(() => cancelled.TrySetResult()))
                    {
                        waiting.TrySetResult();
                        return await stale.Task;
                    }
                default: return null;
            }
        }, NullLogger.Instance);

        var results = new ConcurrentQueue<DiagnosticCheck>();
        var stream = monitor.Observe(Profile);
        var first = stream.Subscribe(results.Enqueue);
        var second = stream.Subscribe(check =>
        {
            if (check.Status == DiagnosticStatus.Missing) removed.TrySetResult();
        });
        await stream.FirstAsync(check => check.IsHealthy).Timeout(Timeout);
        Assert.Equal(1, calls);
        revisions.OnNext(Unit.Default);
        Assert.False(results.Last().IsHealthy);
        await waiting.Task.WaitAsync(Timeout);
        revisions.OnNext(Unit.Default);
        await cancelled.Task.WaitAsync(Timeout);
        await removed.Task.WaitAsync(Timeout);
        stale.SetResult([]);
        first.Dispose();
        Assert.True(revisions.HasObservers);
        Assert.Equal(DiagnosticStatus.Missing, results.Last().Status);
        Assert.Single(results, check => check.IsHealthy);
        second.Dispose();
        Assert.False(revisions.HasObservers);
        Assert.Equal(0, monitor.ActiveProfiles);
    }

    [Fact]
    public async Task AFailedSubscriptionCanBeRestartedAndManagerDisposalDetachesIt()
    {
        var attempts = 0;
        using var revisions = new Subject<Unit>();
        using var monitor = new DiagnosticMonitor(
            _ => ++attempts == 1 ? Observable.Throw<Unit>(new IOException("fixture")) : revisions.StartWith(Unit.Default),
            (_, _) => Task.FromResult<Diagnostic[]?>([]), NullLogger.Instance);
        var checks = monitor.Observe(Profile);
        var observed = new ConcurrentQueue<DiagnosticCheck>();
        using var subscription = checks.Subscribe(observed.Enqueue);
        Assert.Equal(DiagnosticStatus.Failed, observed.Last().Status);
        monitor.Retry(Profile);
        await checks.FirstAsync(check => check.IsHealthy).Timeout(Timeout);
        monitor.Dispose();
        Assert.False(revisions.HasObservers);
        Assert.Equal(0, monitor.ActiveProfiles);
    }
}
