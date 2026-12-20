using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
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
        var name = Path.GetFileName(package.GetFullPath());
        var parts = name.Split('-', 3);
        if (parts.Length != 3 || !Version.TryParse(parts[1], out var version) || !ReleaseBundle.IsDistribution(name, version))
            throw new InvalidDataException("Unrecognized distribution filename.");
        var expected = await AuthenticateAsync(checksums, signature, name, token).ConfigureAwait(false);
        var input = package.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        await using (input.ConfigureAwait(false))
        {
            await ReleaseBundle.CheckBytesAsync(input, expected, token).ConfigureAwait(false);
        }
    }

    public static async Task<string> DownloadAsync(ReleaseBundle offer, Version installed, string folder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        offer.Validate(installed);
        if (!Configured || !ArchiveReview.EngineAvailable) throw new InvalidOperationException("Publisher key or worker unavailable");
        var destination = CheckDestination(offer, folder);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false };
        using var client = new HttpClient(handler, disposeHandler: false);
        client.DefaultRequestHeaders.UserAgent.Add(Sdk.ApplicationConstants.UserAgent);
        using var checksums = new MemoryStream();
        using var signature = new MemoryStream();
        await offer.DownloadPartAsync(client, "SHA256SUMS", checksums, timeout.Token).ConfigureAwait(false);
        await offer.DownloadPartAsync(client, "SHA256SUMS.minisig", signature, timeout.Token).ConfigureAwait(false);
        var manifest = checksums.ToArray();
        var proof = signature.ToArray();
        var expected = await AuthenticateAsync(Utf8.GetString(manifest), Utf8.GetString(proof), offer.Name, timeout.Token).ConfigureAwait(false);

        // A failed transfer never receives an executable name. The final directory appears
        // only after the publisher proof, complete file and checksum have been verified.
        var stage = Path.Combine(folder, $".nma2-{Guid.NewGuid():N}.incomplete");
        var partial = Path.Combine(stage, "payload.part");
        Directory.CreateDirectory(stage);
        var payload = new FileStream(partial, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072, FileOptions.Asynchronous);
        await using (payload.ConfigureAwait(false))
        {
            await offer.DownloadPartAsync(client, offer.Name, payload, timeout.Token).ConfigureAwait(false);
            await payload.FlushAsync(timeout.Token).ConfigureAwait(false);
            payload.Position = 0;
            await ReleaseBundle.CheckBytesAsync(payload, expected, timeout.Token).ConfigureAwait(false);
        }

        using (var sums = new FileStream(Path.Combine(stage, "SHA256SUMS"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await sums.WriteAsync(manifest, timeout.Token).ConfigureAwait(false);
        using (var sig = new FileStream(Path.Combine(stage, "SHA256SUMS.minisig"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await sig.WriteAsync(proof, timeout.Token).ConfigureAwait(false);
        timeout.Token.ThrowIfCancellationRequested();
        File.Move(partial, Path.Combine(stage, offer.Name));
        Directory.Move(stage, destination);
        return destination;
    }

    private static string CheckDestination(ReleaseBundle offer, string folder)
    {
        if (!Path.IsPathFullyQualified(folder) || (OperatingSystem.IsWindows() && folder.StartsWith(@"\\", StringComparison.Ordinal)))
            throw new IOException("Select a local folder.");
        var parent = new DirectoryInfo(folder);
        for (var current = parent; current != null; current = current.Parent)
            if (!current.Exists || current.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Missing or redirected download folder.");
        var destination = Path.Combine(parent.FullName, $"NMA2-{offer.Version.ToString(3)}");
        if (Directory.Exists(destination) || File.Exists(destination) || new FileInfo(destination).LinkTarget != null)
            throw new IOException("Release folder already exists.");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var drive = DriveInfo.GetDrives().OrderByDescending(item => item.Name.Length).FirstOrDefault(item =>
            destination.StartsWith(Path.EndsInDirectorySeparator(item.Name) ? item.Name : item.Name + Path.DirectorySeparatorChar, comparison));
        if (drive == null || drive.AvailableFreeSpace < (long)offer.Length + 1024 * 1024)
            throw new IOException("Insufficient space for the release.");
        return destination;
    }

    private static async Task<byte[]> AuthenticateAsync(string checksums, string signature, string name, CancellationToken token)
    {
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

        return GetChecksum(checksums, name);
    }

    internal static byte[] GetChecksum(string manifest, string name)
    {
        byte[]? result = null;
        using var reader = new StringReader(manifest);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length <= 66 || !line.AsSpan(64, 2).SequenceEqual("  ") ||
                line.AsSpan(0, 64).ContainsAnyExcept(HexDigits) || line.AsSpan(66).ContainsAny('/', '\\', '\0'))
                throw new InvalidDataException("Malformed checksum line");
            if (!line.AsSpan(66).Equals(name, StringComparison.Ordinal)) continue;
            if (result != null)
                throw new InvalidDataException("Ambiguous or invalid checksum");
            result = Convert.FromHexString(line.AsSpan(0, 64));
        }
        return result ?? throw new InvalidDataException("Package missing from signed checksums");
    }
}
