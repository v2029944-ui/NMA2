using System.Buffers;
using System.Net;
using System.Security.Cryptography;

namespace NexusMods.Features.Updates;

/// <summary>Metadata for a stable GitHub release. Never use a download URL from release JSON.</summary>
internal sealed record ReleaseBundle(Version Version, string Name, int Length, string Notes, bool HasManifest)
{
    internal static bool IsDistribution(string name, Version version)
    {
        if (version.Build < 0 || version.Revision >= 0) return false;
        var prefix = $"NMA2-{version.ToString(3)}-";
        return name.StartsWith(prefix, StringComparison.Ordinal) &&
               name[prefix.Length..] is "win-x64-selfcontained.zip" or "win-x64-framework-dependent.zip" or
                   "linux-x64.zip" or "linux-x64.AppImage";
    }

    internal void Validate(Version installed)
    {
        if (!HasManifest || Version <= installed || Length <= 0 || !IsDistribution(Name, Version))
            throw new InvalidDataException("No unique, newer distribution with signature metadata.");
    }

    internal Uri Address(string part)
    {
        if (part is not ("SHA256SUMS" or "SHA256SUMS.minisig") &&
            (!string.Equals(part, Name, StringComparison.Ordinal) || !IsDistribution(Name, Version)))
            throw new InvalidDataException("Unexpected release asset.");
        return new Uri($"https://github.com/v2029944-ui/NMA2/releases/download/v{Version.ToString(3)}/{part}");
    }

    internal async Task DownloadPartAsync(HttpClient client, string part, Stream output, CancellationToken token)
    {
        var bound = string.Equals(part, Name, StringComparison.Ordinal) ? Length : 64 * 1024;
        var url = Address(part);
        for (var redirects = 0; ; redirects++)
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect or HttpStatusCode.SeeOther)
            {
                var location = response.Headers.Location;
                if (redirects >= 2 || location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true, UserInfo.Length: 0 } ||
                    location.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new IOException("Unrecognized release redirect.");
                url = location;
                continue;
            }

            response.EnsureSuccessStatusCode();
            var advertised = response.Content.Headers.ContentLength;
            if (response.StatusCode != HttpStatusCode.OK || advertised is <= 0 || advertised > bound)
                throw new IOException("Invalid release response.");
            using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            try
            {
                long total = 0;
                while (true)
                {
                    var read = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                    if (total > bound) throw new IOException("Release file exceeded its declared limit.");
                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                }

                if (total == 0 || (advertised.HasValue && advertised.Value != total) ||
                    (string.Equals(part, Name, StringComparison.Ordinal) && total != Length))
                    throw new IOException("Incomplete release asset.");
                return;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    internal static async Task CheckBytesAsync(Stream input, byte[] expected, CancellationToken token)
    {
        var digest = await SHA256.HashDataAsync(input, token).ConfigureAwait(false);
        if (!digest.AsSpan().SequenceEqual(expected))
            throw new CryptographicException("File does not match the signed checksum.");
    }
}
