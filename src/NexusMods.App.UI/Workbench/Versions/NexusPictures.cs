using System.Buffers;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using NexusMods.Paths;
using NexusMods.Sdk.IO;

namespace NexusMods.App.UI.Workbench;

/// <summary>Optional large images. No account headers, cookies, redirects or signed URLs on disk.</summary>
internal sealed class NexusPictures(AbsolutePath directory, HttpClient? client, MissingPictures missing)
{
    private static readonly SearchValues<char> HexDigits = SearchValues.Create("0123456789ABCDEF");

    internal NexusPictures(string directory, HttpClient? client = null)
        : this(FileSystem.Shared.FromUnsanitizedFullPath(directory), client, new MissingPictures()) { }

    private static readonly HttpClient Anonymous = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    });
    private readonly SemaphoreSlim[] _gates = Enumerable.Range(0, 8).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(14);
    private const long Budget = 64 * 1024 * 1024;

    internal static bool Allowed(Uri? uri) => uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true } &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        (uri.IdnHost == "nexusmods.com" || uri.IdnHost.EndsWith(".nexusmods.com", StringComparison.OrdinalIgnoreCase));

    private AbsolutePath PathFor(Uri uri)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
        return directory.Combine(digest + ".png");
    }

    internal async Task<byte[]?> GetAsync(Uri address, CancellationToken token, bool cachedOnly = false)
    {
        if (!Allowed(address)) return null;
        // Visible rows, the details card and the viewer can all request the same page.
        var gate = _gates[(int)((uint)address.GetHashCode() % (uint)_gates.Length)];
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { return await LoadAsync(address, token, cachedOnly).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private async Task<byte[]?> LoadAsync(Uri address, CancellationToken token, bool cachedOnly)
    {
        var path = PathFor(address);
        byte[]? cached = null;
        try
        {
            if (path.FileExists && path.FileInfo.Size.Value is > 0 and <= PreviewImage.MaxBytes)
            {
                var input = path.Open(FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                await using var cleanup = input.ConfigureAwait(false);
                cached = PreviewImage.Render(await PreviewImage.ReadAsync(input, token).ConfigureAwait(false));
                if (cachedOnly || path.FileInfo.LastWriteTimeUtc > DateTime.UtcNow - MaxAge) return cached;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
        if (cachedOnly || missing.Contains(path.FileName.ToString())) return cached;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            using var response = await (client ?? Anonymous)
                .GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                missing.Record(path.FileName.ToString());
                return cached;
            }
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > PreviewImage.MaxBytes)
                return cached;
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            var bytes = await PreviewImage.ReadAsync(stream, timeout.Token).ConfigureAwait(false);
            var picture = PreviewImage.Render(bytes);
            token.ThrowIfCancellationRequested();
            await RememberAsync(path, picture, token).ConfigureAwait(false);
            return picture;
        }
        catch (Exception e) when (!token.IsCancellationRequested &&
            e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
        {
            return cached;
        }
    }

    private async Task RememberAsync(AbsolutePath path, byte[] picture, CancellationToken token)
    {
        try
        {
            await LocalFiles.ReplaceAsync(path, picture, token).ConfigureAwait(false);

            long total = 0;
            foreach (var file in directory.EnumerateFiles("*.png", false).Where(f => f.FileName.Length == 68 &&
                         f.FileName.AsSpan(0, 64).IndexOfAnyExcept(HexDigits) < 0)
                     .OrderByDescending(f => f.FileInfo.LastWriteTimeUtc))
            {
                token.ThrowIfCancellationRequested();
                total += (long)file.FileInfo.Size.Value;
                if (total > Budget) file.Delete();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A read-only cache must not block the preview.
        }
    }
}
