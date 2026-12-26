using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using NexusMods.Features.Updates;

namespace NexusMods.Games.REEngine;

/// <summary>Reads one local archive. No files are extracted and no installation is required.</summary>
public static class RePackageReader
{
    public static async Task<RePackageRead> ReadAsync(string absolutePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var started = Stopwatch.GetTimestamp();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ArchivePreviewWorker.Deadline);
        try
        {
            return await Task.Run(() => InspectAsync(absolutePath, started, deadline.Token), deadline.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (Failure(error) is { } status)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Failed(deadline.IsCancellationRequested ? RePackageReadStatus.TimedOut : status);
        }
    }

    private static async Task<RePackageRead> InspectAsync(string path, long started, CancellationToken token)
    {
        var normalized = ReLocalPath.Normalize(path, directory: false);
        if (!ArchiveReview.Supports(normalized)) return Failed(RePackageReadStatus.Unsupported);

        using var file = ReLocalHandle.Open(normalized);
        if (!ArchiveReview.Supports(file.Path)) return Failed(RePackageReadStatus.Unsupported);
        var length = file.Info.Length;
        if (length > RePackageLimits.Total) return Failed(RePackageReadStatus.LimitExceeded, length);
        var format = file.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "zip" : "7z";
        var digest = Digest(file, token);
        file.Recheck();

        var reply = await ArchivePreviewWorker.InspectAsync(WorkerPath(file), format, digest, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!reply.HasValue) return Failed(RePackageReadStatus.Changed);
        var result = RePackageWire.Inspect(reply.Value.Span, digest, length, format.Equals("zip", StringComparison.Ordinal), token);
        file.Recheck();
        token.ThrowIfCancellationRequested();
        if (!result.Tree.Complete) return result;

        var cover = RePackageCover.ForSource(file.Path, file.Parent!, file.Info, format, digest, started);
        return result with { Tree = cover.Attach(result.Tree, token) };
    }

    // On Windows the whole chain denies rename and replacement. On Linux the worker
    // must open the parent's held descriptor, even if an ancestor was renamed.
    internal static string WorkerPath(ReLocalHandle file) => OperatingSystem.IsLinux()
        ? FormattableString.Invariant($"/proc/{Environment.ProcessId}/fd/{file.Handle.DangerousGetHandle().ToInt64()}")
        : file.Path;

    private static string Digest(ReLocalHandle file, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long offset = 0;
        while (offset < file.Info.Length)
        {
            token.ThrowIfCancellationRequested();
            var size = (int)Math.Min(buffer.Length, file.Info.Length - offset);
            var count = RandomAccess.Read(file.Handle, buffer.AsSpan(0, size), offset);
            if (count == 0) throw new ReLocalException(ReEvidenceStatus.Changed);
            hash.AppendData(buffer.AsSpan(0, count));
            offset += count;
        }

        token.ThrowIfCancellationRequested();
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private static RePackageRead Failed(RePackageReadStatus reason, long? length = null) =>
        new(new RePackageTree(null, [], false), reason, length, null, null);

    internal static RePackageReadStatus? Failure(Exception error) => error switch
    {
        OperationCanceledException or TimeoutException => RePackageReadStatus.TimedOut,
        Win32Exception or BadImageFormatException => RePackageReadStatus.WorkerUnavailable,
        UnauthorizedAccessException or System.Security.SecurityException => RePackageReadStatus.AccessDenied,
        InvalidDataException or JsonException or FormatException => RePackageReadStatus.InvalidResponse,
        IOException io => ReLocalException.Describe(io) switch
        {
            ReEvidenceStatus.Missing => RePackageReadStatus.Missing,
            ReEvidenceStatus.UnsafePath => RePackageReadStatus.UnsafePath,
            ReEvidenceStatus.AccessDenied => RePackageReadStatus.AccessDenied,
            ReEvidenceStatus.Busy => RePackageReadStatus.Busy,
            ReEvidenceStatus.Changed => RePackageReadStatus.Changed,
            ReEvidenceStatus.TooLarge => RePackageReadStatus.LimitExceeded,
            _ => RePackageReadStatus.Unreadable,
        },
        _ => null,
    };
}
