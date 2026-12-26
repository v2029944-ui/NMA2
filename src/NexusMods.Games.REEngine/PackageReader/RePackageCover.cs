using System.Diagnostics;
using System.Threading.Channels;
using NexusMods.Features.Updates;

namespace NexusMods.Games.REEngine;

/// <summary>All candidates in one snapshot share a single selection and one remaining active-time budget.</summary>
internal sealed class RePackageCover(TimeSpan budget, Func<RePackageEntry, CancellationToken, Task<ReadOnlyMemory<byte>>> fetch)
{
    // Each source owns a separate read budget. Bound concurrent native workers across windows too.
    private static readonly SemaphoreSlim CoverWorker = new(1, 1);

    // A cancelled worker may still be closing its pipes. A new request for that same
    // image must wait its turn, with an independently cancellable wait.
    private readonly Channel<byte> _turn = Channel.CreateBounded<byte>(1);
    private readonly Lock _gate = new();
    private TimeSpan _remaining = budget;
    private int? _selected;
    private long? _activeSince;

    internal RePackageTree Attach(RePackageTree tree, CancellationToken token)
    {
        RePackageEntry[]? entries = null;
        for (var i = 0; i < tree.Entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = tree.Entries[i];
            if (entry.Kind != ReEntryKind.File || entry.Flags != ReEntryTraits.None || entry.Size is <= 0 or > RePackageLimits.Cover ||
                !(entry.Name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                  entry.Name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                  entry.Name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)) ||
                !RePackagePath.IsValid(entry.Name.Replace('\\', '/'))) continue;

            entries ??= tree.Entries.ToArray();
            entries[i] = entry with { ReadCoverAsync = cancellation => ReadAsync(entry, cancellation) };
        }

        token.ThrowIfCancellationRequested();
        return entries is null ? tree : new RePackageTree(tree.Sha256, entries, tree.Complete);
    }

    private async ValueTask<ReadOnlyMemory<byte>> ReadAsync(RePackageEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TimeSpan timeout;
        lock (_gate)
        {
            if (_selected.HasValue && _selected != entry.Ordinal) throw Unavailable();
            _selected = entry.Ordinal;
            timeout = _activeSince is { } start ? _remaining - Stopwatch.GetElapsedTime(start) : _remaining;
        }

        if (timeout <= TimeSpan.Zero) throw Expired();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            await _turn.Writer.WriteAsync(0, deadline.Token).ConfigureAwait(false);
            return await RunAsync(entry, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (RePackageReader.Failure(error).HasValue)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested)
            {
                lock (_gate) _remaining = TimeSpan.Zero;
                throw Expired();
            }
            if (error is TimeoutException) throw Expired();
            throw Unavailable();
        }
    }

    private async Task<ReadOnlyMemory<byte>> RunAsync(RePackageEntry entry, CancellationToken token)
    {
        var begin = Stopwatch.GetTimestamp();
        TimeSpan allowance;
        lock (_gate)
        {
            _activeSince = begin;
            allowance = _remaining;
        }
        try
        {
            token.ThrowIfCancellationRequested();
            if (allowance <= TimeSpan.Zero) throw Expired();
            var bytes = await Task.Run(() => fetch(entry, token), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (Stopwatch.GetElapsedTime(begin) >= allowance) throw Expired();
            return bytes;
        }
        finally
        {
            lock (_gate)
            {
                _remaining -= Stopwatch.GetElapsedTime(begin);
                _activeSince = null;
            }
            _ = _turn.Reader.TryRead(out _);
        }
    }

    internal static RePackageCover ForSource(string path, ReRootSelection parent, ReLocalInfo observed,
        string format, string digest, long started)
    {
        return new RePackageCover(ArchivePreviewWorker.Deadline - Stopwatch.GetElapsedTime(started), FetchAsync);

        async Task<ReadOnlyMemory<byte>> FetchAsync(RePackageEntry entry, CancellationToken token)
        {
            await CoverWorker.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                return await ReadFileAsync(entry, token).ConfigureAwait(false);
            }
            finally
            {
                CoverWorker.Release();
            }
        }

        async Task<ReadOnlyMemory<byte>> ReadFileAsync(RePackageEntry entry, CancellationToken token)
        {
            var volumeRoot = string.Equals(Path.GetPathRoot(path), parent.Path, StringComparison.Ordinal);
            using var file = ReLocalHandle.Open(path, expectedRoot: volumeRoot ? null : parent);
            if (file.Info != observed || file.Parent != parent) throw Unavailable();
            var reply = await ArchivePreviewWorker.ReadCoverAsync(RePackageReader.WorkerPath(file), format, digest, entry.Ordinal,
                entry.Sha256!, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!reply.HasValue) throw Unavailable();

            var bytes = RePackageWire.Cover(reply.Value.Span, digest, entry, token);
            file.Recheck();
            token.ThrowIfCancellationRequested();
            return bytes;
        }
    }

    private static IOException Unavailable() => new("Archive cover unavailable");
    private static TimeoutException Expired() => new("Archive cover timed out");
}
