using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Networking.NexusWebApi;

/// <summary>Matches a single explicitly confirmed file to its browser handoff. Nothing is persisted.</summary>
public sealed class NexusDownloadQueue
{
    public readonly record struct Request(string Domain, ModId Mod, FileId File, UserId? Account);

    public sealed class Source
    {
        internal Source(NXMModUrl? link, string? path, string? fingerprint = null) => (Link, Archive, Fingerprint) = (link, path, fingerprint);
        public string? Fingerprint { get; }
        public NXMModUrl? Link { get; }
        public string? Archive { get; }
    }

    private sealed record Pending(Request Request, TaskCompletionSource<Source> Completion);

    private Pending? _pending;

    public async Task<Source> WaitAsync(Request request, Action openPage, CancellationToken token,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(openPage);
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<Source>(TaskCreationOptions.RunContinuationsAsynchronously);
        var current = new Pending(request, completion);
        if (Interlocked.CompareExchange(ref _pending, current, null) != null)
            throw new InvalidOperationException("A browser download is already pending");
        try
        {
            // File selection, cancellation and timeout must all complete the same promise.
            // A separate WaitAsync timer can win after TrySetResult succeeds if continuations
            // are still waiting for a thread, or let a late selection report success.
            using var cancellation = token.Register(static (state, ct) =>
                ((Pending)state!).Completion.TrySetCanceled(ct), current);
            token.ThrowIfCancellationRequested();
            openPage();
            var limit = timeout ?? TimeSpan.FromMinutes(10);
            if (limit == TimeSpan.Zero) current.Completion.TrySetException(new TimeoutException());
            using var timer = TimeProvider.System.CreateTimer(static state =>
                ((Pending)state!).Completion.TrySetException(new TimeoutException()),
                current, limit == TimeSpan.Zero ? Timeout.InfiniteTimeSpan : limit, Timeout.InfiniteTimeSpan);
            return await completion.Task.ConfigureAwait(false);
        }
        finally { Interlocked.CompareExchange(ref _pending, null, current); }
    }

    public bool SelectArchive(Request request, string path, string? fingerprint = null)
    {
        var current = Volatile.Read(ref _pending);
        return current != null && current.Request == request && !string.IsNullOrWhiteSpace(path) &&
            current.Completion.TrySetResult(new Source(null, path, fingerprint));
    }

    /// <summary>Unrelated links are left to the ordinary library handler.</summary>
    public bool TryAccept(NXMModUrl link, UserId? signedIn)
    {
        var current = Volatile.Read(ref _pending);
        if (current == null) return false;
        var requested = current.Request;
        if (requested.Account == null || link.FileId != requested.File || link.ModId != requested.Mod ||
            !string.Equals(requested.Domain, link.Game, StringComparison.OrdinalIgnoreCase)) return false;

        try
        {
            if (signedIn == requested.Account && link.User == requested.Account &&
                link.ExpireTime > DateTime.UtcNow && link.Key is { } key && !string.IsNullOrWhiteSpace(key.Value))
            {
                current.Completion.TrySetResult(new Source(link, null));
                return true;
            }
        }
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException)
        {
            // Do not retain the original exception. It can include part of the signed URL.
        }
        current.Completion.TrySetException(new InvalidBrowserLinkException());
        return true;
    }
}

public sealed class InvalidBrowserLinkException : Exception;
