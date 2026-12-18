using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NexusMods.App.UI.Workbench;
using NexusMods.Paths;
using NexusMods.Sdk.IO;

namespace NexusMods.Features.Updates;

/// <summary>Verify a local distribution against the publisher key embedded in this installation.</summary>
internal static class ReleaseVerifier
{
    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789abcdefABCDEF");
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly string? Publisher = ReadPublicKey();
    private const int ManifestLimit = 64 * 1024;

    public static bool Configured => !string.IsNullOrEmpty(Publisher);

    private static string? ReadPublicKey()
    {
        using var resource = typeof(ReleaseVerifier).Assembly.GetManifestResourceStream("NMA2.minisign.pub");
        if (resource == null) return null;
        using var reader = new StreamReader(resource, Encoding.UTF8);
        var line = reader.ReadLine();
        if (line?.StartsWith("untrusted comment:", StringComparison.Ordinal) == true) line = reader.ReadLine();
        return line?.Trim();
    }

    public static async Task VerifyAsync(AbsolutePath package, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Configured || !ArchiveReview.EngineAvailable) throw new InvalidOperationException("Publisher key or worker unavailable");
        var folder = package.Parent;
        var checksums = Utf8.GetString(LocalFiles.ReadBounded(folder.Combine("SHA256SUMS"), ManifestLimit));
        var signature = Utf8.GetString(LocalFiles.ReadBounded(folder.Combine("SHA256SUMS.minisig"), ManifestLimit));
        var request = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = ArchiveReview.Protocol,
            publicKey = Publisher,
            checksums,
            signature,
        }, ArchiveReview.Json);

        using var worker = new Process { StartInfo = ReviewWorker.StartInfo(ArchiveReview.Engine) };
        worker.StartInfo.ArgumentList.Add("--verify-release");
        var reply = await ReviewWorker.ExchangeAsync(worker, request, 0, null, TimeSpan.FromSeconds(15), 32, token)
            .ConfigureAwait(false);
        if (!reply.Span.SequenceEqual("verified\n"u8)) throw new InvalidDataException("Invalid signature response");

        var name = Path.GetFileName(package.GetFullPath());
        var expected = GetChecksum(checksums, name);
        var input = package.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        await using (input.ConfigureAwait(false))
        {
            var digest = await SHA256.HashDataAsync(input, token).ConfigureAwait(false);
            if (!digest.AsSpan().SequenceEqual(expected)) throw new InvalidDataException("File does not match signed checksum");
        }
    }

    private static byte[] GetChecksum(string manifest, string name)
    {
        byte[]? result = null;
        using var reader = new StringReader(manifest);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length <= 66 || !line.AsSpan(64, 2).SequenceEqual("  ") ||
                !line.AsSpan(66).Equals(name, StringComparison.Ordinal)) continue;

            if (result != null || line.AsSpan(0, 64).ContainsAnyExcept(HexDigits))
                throw new InvalidDataException("Ambiguous or invalid checksum");
            result = Convert.FromHexString(line.AsSpan(0, 64));
        }
        return result ?? throw new InvalidDataException("Package missing from signed checksums");
    }
}
