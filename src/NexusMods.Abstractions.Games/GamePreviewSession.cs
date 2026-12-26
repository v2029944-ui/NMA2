using System.Collections.Immutable;
using System.Reactive.Disposables;

namespace NexusMods.Abstractions.Games;

/// <summary>
/// One read per game, shared across views in the current process. A pending scan never exposes the previous
/// snapshot. The last observer leaving invalidates the request even when the underlying reader ignores cancellation.
/// </summary>
public abstract class GamePreviewSession(GamePreview card)
{
    private const int HistoryLimit = 32;
    private const int InstallationLimit = 8;
    private readonly Dictionary<string, (GameInspection Last, ImmutableArray<InspectionChange> Changes, long Order)> _histories =
        new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly List<Action> _observers = [];
    private CancellationTokenSource? _pending;
    private InspectionState _state = new(0, false, null, null, []);
    private Observation? _last;
    private string? _requestedRoot;

    public GamePreview Card { get; } = card;
    public virtual GameArchiveSource? Archives => null;
    public InspectionState State { get { lock (_gate) return _state; } }

    public IDisposable Observe(Action changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        lock (_gate) _observers.Add(changed);
        return Disposable.Create(() =>
        {
            CancellationTokenSource? abandoned = null;
            lock (_gate)
            {
                _observers.Remove(changed);
                if (_observers.Count == 0 && _pending is not null)
                    abandoned = Revoke(null);
            }

            Cancel(abandoned);
        });
    }

    /// <summary>Join an active scan on re-entry. A new explicit selection always supersedes the older one.</summary>
    public Task CheckAsync(string? root = null, bool force = false)
    {
        CancellationTokenSource? previous;
        Task read;
        lock (_gate)
        {
            var hasSnapshot = root is null && _state.Result is not null;
            var sameRead = _pending is not null && (root is null || string.Equals(_requestedRoot, root, StringComparison.Ordinal));
            if (!force && (hasSnapshot || sameRead))
                return Task.CompletedTask;

            var request = new CancellationTokenSource();
            previous = _pending;
            _requestedRoot = root;
            _pending = request;
            _state = new InspectionState(_state.Generation + 1, true, null, null, []);
            read = RunAsync(request, root, _state.Generation, _last);
        }

        Cancel(previous);
        Notify();
        return read;
    }

    public void Cancel()
    {
        CancellationTokenSource? request;
        lock (_gate)
        {
            if (_pending is null) return;
            request = Revoke(Sdk.Localization.UiText.Cancelled);
        }
        Cancel(request);
        Notify();
    }

    protected record Observation(GameInspection Report, string? HistoryKey = null);

    protected abstract Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
        CancellationToken cancellationToken);

    private async Task RunAsync(CancellationTokenSource owner, string? root, long generation, Observation? previous)
    {
        var token = owner.Token;
        Observation? result = null;
        try
        {
            result = await Task.Run(() => InspectAsync(root, generation, previous, token), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or UnauthorizedAccessException or System.Security.SecurityException or
                                       ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // Storage and picker exceptions may include private paths. Never export them.
            result = null;
        }
        finally
        {
            var publish = false;
            lock (_gate)
            {
                if (ReferenceEquals(owner, _pending))
                {
                    _pending = null;
                    _state = new InspectionState(generation, false, result?.Report,
                        result is null ? Sdk.Localization.UiText.InspectUnavailable : null, Record(result, generation));
                    if (result is not null) _last = result;
                    publish = true;
                }
            }

            owner.Dispose();
            if (publish) Notify();
        }
    }

    private ImmutableArray<InspectionChange> Record(Observation? current, long generation)
    {
        if (current?.Report.Selected is not { } selected) return [];
        var key = current.HistoryKey ?? selected;
        var history = _histories.TryGetValue(key, out var prior)
            ? Changes(prior.Last, current.Report, prior.Changes)
            : ImmutableArray<InspectionChange>.Empty;
        _histories[key] = (current.Report, history, generation);
        if (_histories.Count > InstallationLimit)
            _histories.Remove(_histories.MinBy(item => item.Value.Order).Key);
        return history;
    }

    private CancellationTokenSource? Revoke(string? message)
    {
        var request = _pending;
        _pending = null;
        _state = new InspectionState(_state.Generation + 1, false, null, message, []);
        return request;
    }

    private static void Cancel(CancellationTokenSource? request)
    {
        if (request is null) return;
        try { request.Cancel(); }
        catch (ObjectDisposedException) { /* completion already won */ }
    }

    private void Notify()
    {
        Action[] observers;
        lock (_gate) observers = [.. _observers];
        foreach (var changed in observers) changed();
    }

    private static ImmutableArray<InspectionChange> Changes(GameInspection before, GameInspection after,
        ImmutableArray<InspectionChange> history)
    {
        var changes = ImmutableArray.CreateBuilder<InspectionChange>();
        void Compare(string name, string oldValue, string newValue)
        {
            if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
                changes.Add(new InspectionChange(after.CheckedAt, name, oldValue, newValue));
        }

        Compare(Sdk.Localization.UiText.InspectSelected, before.Selected ?? "—", after.Selected ?? "—");
        Compare(Sdk.Localization.UiText.InspectCompatibility, before.Status, after.Status);
        Compare(Sdk.Localization.UiText.Version, before.Version, after.Version);
        var oldFacts = before.Capabilities.Concat(before.Details).Concat(before.Fingerprints);
        var newFacts = after.Capabilities.Concat(after.Details).Concat(after.Fingerprints);
        var prior = oldFacts.ToLookup(f => f.Name, StringComparer.Ordinal);
        var current = newFacts.ToLookup(f => f.Name, StringComparer.Ordinal);
        foreach (var key in prior.Select(x => x.Key).Union(current.Select(x => x.Key), StringComparer.Ordinal))
        {
            Compare(key, string.Join(", ", prior[key].Select(x => x.Value)), string.Join(", ", current[key].Select(x => x.Value)));
        }

        return [.. changes.Concat(history).Take(HistoryLimit)];
    }
}
