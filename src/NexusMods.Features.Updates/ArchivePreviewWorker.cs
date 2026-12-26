using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace NexusMods.Features.Updates;

/// <summary>Protocol for one local archive. A null reply means the worker rejected a changed source.</summary>
public static class ArchivePreviewWorker
{
    private static readonly SearchValues<char> Hex = SearchValues.Create("0123456789abcdef");

    public static TimeSpan Deadline => ReviewWorker.Deadline;
    public static int ResponseLimit => ReviewWorker.ResponseLimit;

    public static Task<ReadOnlyMemory<byte>?> InspectAsync(string path, string format, string sha256, CancellationToken token)
    {
        Validate(path, format, sha256, token);
        var message = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, path, format, sha256 });
        return ExchangeAsync(message, cover: false, token);
    }

    public static Task<ReadOnlyMemory<byte>?> ReadCoverAsync(string path, string format, string sha256, int ordinal,
        string entrySha256, CancellationToken token)
    {
        Validate(path, format, sha256, token);
        if (ordinal is < 0 or >= 100_000 || !IsDigest(entrySha256))
            throw new InvalidDataException("Invalid archive entry");
        var message = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, path, format, sha256, ordinal, entrySha256 });
        return ExchangeAsync(message, cover: true, token);
    }

    private static bool IsDigest(string value) =>
        value is { Length: 64 } && !value.AsSpan().ContainsAnyExcept(Hex);

    private static void Validate(string path, string format, string sha256, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (format is not ("zip" or "7z") || !IsDigest(sha256) || !IsSource(path, format))
            throw new InvalidDataException("Invalid archive request");
    }

    private static bool IsSource(string path, string format)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 32767) return false;
        if (OperatingSystem.IsWindows())
            return Path.IsPathFullyQualified(path) && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
                   !path.AsSpan(2).Contains(':') && string.Equals(Path.GetFullPath(path), path, StringComparison.Ordinal) &&
                   path.EndsWith("." + format, StringComparison.OrdinalIgnoreCase);

        // Launch only on a descriptor still held by this process, never a newly resolved Unix path.
        var prefix = FormattableString.Invariant($"/proc/{Environment.ProcessId}/fd/");
        return OperatingSystem.IsLinux() && path.StartsWith(prefix, StringComparison.Ordinal) &&
               int.TryParse(path.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var file) && file >= 0;
    }

    private static async Task<ReadOnlyMemory<byte>?> ExchangeAsync(byte[] request, bool cover, CancellationToken token)
    {
        using var process = new Process { StartInfo = ReviewWorker.StartInfo(ArchiveReview.Engine) };
        process.StartInfo.ArgumentList.Add(cover ? "--read-cover" : "--inspect-package");
        try
        {
            return await ReviewWorker.ExchangeAsync(process, request, 1, null, Deadline, ResponseLimit, token)
                .ConfigureAwait(false);
        }
        catch (InvalidDataException) when (process.HasExited && process.ExitCode == 3)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
