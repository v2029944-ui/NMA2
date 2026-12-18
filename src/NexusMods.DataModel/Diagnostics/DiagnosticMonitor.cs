using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.DataModel.Diagnostics;

internal sealed partial class DiagnosticMonitor(
    Func<LoadoutId, IObservable<Unit>> revisions,
    Func<LoadoutId, CancellationToken, Task<Diagnostic[]?>> diagnose,
    ILogger logger) : IDisposable
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Could not complete profile diagnostics")]
    private static partial void LogFailure(ILogger logger, Exception error);

    private readonly Lock _gate = new();
    private readonly Dictionary<LoadoutId, Session> _active = [];
    private bool _disposed;

    internal int ActiveProfiles
    {
        get { lock (_gate) return _active.Count; }
    }

    public IObservable<DiagnosticCheck> Observe(LoadoutId id) => Observable.Create<DiagnosticCheck>(observer =>
    {
        Session session;
        IDisposable subscription;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_active.TryGetValue(id, out session!))
            {
                session = new Session();
                _active.Add(id, session);
            }
            session.Readers++;
            subscription = session.Results.Subscribe(observer);
        }

        if (Interlocked.Exchange(ref session.Started, 1) == 0)
        {
            session.Connection.Disposable = session.Retry
                .StartWith(Unit.Default)
                .Select(_ => Watch(id))
                .Switch()
                .Subscribe(session.Results);
        }

        return Disposable.Create(() =>
        {
            subscription.Dispose();
            lock (_gate)
            {
                if (--session.Readers != 0 || !_active.Remove(id)) return;
            }
            session.Dispose();
        });
    });

    private IObservable<DiagnosticCheck> Watch(LoadoutId id)
    {
        var pending = new DiagnosticCheck(DiagnosticStatus.Waiting);
        return Observable.Defer(() => revisions(id))
            .Select((_, index) =>
            {
                var check = Observable.FromAsync(token => ExecuteAsync(id, token))
                    .StartWith(new DiagnosticCheck(DiagnosticStatus.Running));

                // Invalidate the old result on the change itself. Debounce only the new work.
                return index == 0 ? check : Observable.Timer(TimeSpan.FromMilliseconds(150))
                    .SelectMany(_ => check)
                    .StartWith(pending);
            })
            .Switch()
            .StartWith(pending)
            .Catch<DiagnosticCheck, Exception>(error => Observable.Return(Failure(error)));
    }

    private async Task<DiagnosticCheck> ExecuteAsync(LoadoutId id, CancellationToken token)
    {
        try
        {
            var results = await diagnose(id, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return results is null
                ? new DiagnosticCheck(DiagnosticStatus.Missing)
                : new DiagnosticCheck(DiagnosticStatus.Succeeded, results);
        }
        catch (Exception error) when (error is not (OutOfMemoryException or AccessViolationException or StackOverflowException))
        {
            return Failure(error);
        }
    }

    private DiagnosticCheck Failure(Exception error)
    {
        if (error is OperationCanceledException) return new DiagnosticCheck(DiagnosticStatus.Cancelled);
        LogFailure(logger, error);
        return new DiagnosticCheck(DiagnosticStatus.Failed);
    }

    public void Retry(LoadoutId id)
    {
        Session? session;
        lock (_gate) session = _active.GetValueOrDefault(id);
        session?.Retry.OnNext(Unit.Default);
    }

    public void Dispose()
    {
        Session[] active;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            active = _active.Values.ToArray();
            _active.Clear();
        }
        foreach (var session in active) session.Dispose();
    }

    private sealed class Session : IDisposable
    {
        public readonly ISubject<Unit> Retry = Subject.Synchronize(new Subject<Unit>());
        public readonly ReplaySubject<DiagnosticCheck> Results = new(1);
        public readonly SingleAssignmentDisposable Connection = new();
        public int Readers;
        public int Started;

        public void Dispose()
        {
            Connection.Dispose();
            Retry.OnCompleted();
            Results.OnCompleted();
            Results.Dispose();
        }
    }
}
