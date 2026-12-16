using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace NexusMods.App.UI.Workbench;

/// <summary>Optional large images. No account headers, cookies, redirects or signed URLs on disk.</summary>
internal sealed class NexusPictures(string directory, HttpClient? client = null)
{
    private static readonly HttpClient Anonymous = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    });
    private readonly SemaphoreSlim[] _gates = Enumerable.Range(0, 8).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(14);
    private const long Budget = 64 * 1024 * 1024;

    internal static bool Allowed(Uri? uri) => uri is { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true } &&
        uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        (uri.IdnHost == "nexusmods.com" || uri.IdnHost.EndsWith(".nexusmods.com", StringComparison.OrdinalIgnoreCase));

    private string PathFor(Uri uri)
    {
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
        return Path.Combine(directory, digest + ".png");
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
            var file = new FileInfo(path);
            if (file.Exists && file.Length is > 0 and <= PreviewImage.MaxBytes)
            {
                cached = PreviewImage.Render(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false));
                if (cachedOnly || file.LastWriteTimeUtc > DateTime.UtcNow - MaxAge) return cached;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { }
        if (cachedOnly) return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            using var response = await (client ?? Anonymous)
                .GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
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

    private async Task RememberAsync(string path, byte[] picture, CancellationToken token)
    {
        try
        {
            var folder = Directory.CreateDirectory(directory);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temp, picture, token).ConfigureAwait(false);
                File.Move(temp, path, overwrite: true);
            }
            finally { File.Delete(temp); }

            long total = 0;
            foreach (var file in folder.EnumerateFiles("*.png").Where(f => f.Name.Length == 68 &&
                         f.Name.AsSpan(0, 64).IndexOfAnyExcept("0123456789ABCDEF") < 0)
                     .OrderByDescending(f => f.LastWriteTimeUtc))
            {
                total += file.Length;
                if (total > Budget) file.Delete();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A read-only cache must not block the preview.
        }
    }
}
