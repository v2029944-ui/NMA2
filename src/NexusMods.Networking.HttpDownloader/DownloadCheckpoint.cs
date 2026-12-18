using System.Security.Cryptography;
using System.Text;
using NexusMods.Paths;

namespace NexusMods.Networking.HttpDownloader;

/// <summary>Only a validated prefix may survive a restart. The sidecar contains a digest,
/// never the original signed URL or the server's header values.</summary>
internal static class DownloadCheckpoint
{
    private static string? Validator(HttpDownloadState state, long length)
    {
        if (!state.AcceptRanges.Value || !state.ETag.HasValue || state.ETag.Value.IsWeak ||
            !state.ContentLength.HasValue || length <= 0 || (ulong)length >= state.ContentLength.Value.Value) return null;
        return FormattableString.Invariant($"{state.ContentLength.Value.Value}/{length}/{state.ETag.Value.Tag}");
    }

    private static async Task<byte[]> Fingerprint(Stream stream, string validator, CancellationToken token)
    {
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(validator));
        var buffer = new byte[131072];
        int count;
        while ((count = await stream.ReadAsync(buffer, token)) > 0) hash.AppendData(buffer.AsSpan(0, count));
        return hash.GetHashAndReset();
    }

    internal static async Task<long> Resume(AbsolutePath path, Stream stream, HttpDownloadState state, CancellationToken token)
    {
        var checkpoint = HttpDownloadJob.CheckpointPath(path);
        var validator = Validator(state, stream.Length);
        if (validator == null || !checkpoint.FileExists || checkpoint.FileInfo.Size.Value != SHA256.HashSizeInBytes) return 0;
        var expected = await checkpoint.ReadAllBytesAsync(token).ConfigureAwait(false);
        var hash = await Fingerprint(stream, validator, token);
        return expected.AsSpan().SequenceEqual(hash) ? stream.Length : 0;
    }

    internal static async Task Save(AbsolutePath path, Stream stream, HttpDownloadState state)
    {
        try
        {
            await stream.FlushAsync();
            var validator = Validator(state, stream.Length);
            if (validator == null) return;
            var hash = await Fingerprint(stream, validator, CancellationToken.None);
            await HttpDownloadJob.CheckpointPath(path).WriteAllBytesAsync(hash).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Preserve the original download failure. The next run can still restart from zero.
        }
    }
}
