using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Networking.NexusWebApi;

/// <summary>Matches a single explicitly confirmed file to its browser handoff. Nothing is persisted.</summary>
public sealed class NexusDownloadQueue
{
    public readonly record struct Request(string Domain, ModId Mod, FileId File, UserId? Account);

    public sealed class Source
    {
        internal Source(NXMModUrl? link, string? path) => (Link, Archive) = (link, path);
        public NXMModUrl? Link { get; }
        public string? Archive { get; }
    }

    private sealed class Pending(Request request)
    {
        public Request Request { get; } = request;
        public TaskCompletionSource<Source> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private Pending? _pending;

    public async Task<Source> WaitAsync(Request request, Action openPage, CancellationToken token,
        TimeSpan? timeout = null)
    {
        token.ThrowIfCancellationRequested();
        var current = new Pending(request);
        if (Interlocked.CompareExchange(ref _pending, current, null) != null)
            throw new InvalidOperationException("A browser download is already pending");
        try
        {
            // Register before opening the page. Some browsers return to the client immediately.
            openPage();
            return await current.Completion.Task.WaitAsync(timeout ?? TimeSpan.FromMinutes(10), token);
        }
        finally { Interlocked.CompareExchange(ref _pending, null, current); }
    }

    public bool SelectArchive(Request request, string path)
    {
        var current = Volatile.Read(ref _pending);
        return current != null && current.Request == request && !string.IsNullOrWhiteSpace(path) &&
            current.Completion.TrySetResult(new Source(null, path));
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
