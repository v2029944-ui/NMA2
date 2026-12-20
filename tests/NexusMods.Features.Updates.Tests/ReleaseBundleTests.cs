using System.Net;
using System.Security.Cryptography;

namespace NexusMods.Features.Updates.Tests;

public sealed class ReleaseBundleTests
{
    private static readonly ReleaseBundle Bundle = new(new Version(1, 2, 3), "NMA2-1.2.3-win-x64-selfcontained.zip", 3, "test", true);

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(reply(request));
        }
    }

    [Fact]
    public void OnlyANewerStableDistributionWithManifestCanBePrepared()
    {
        var previous = new Version(1, 2, 2);
        Bundle.Validate(previous);
        Assert.Throws<InvalidDataException>(() => Bundle.Validate(Bundle.Version));
        Assert.Throws<InvalidDataException>(() => Bundle.Validate(new Version(2, 0, 0)));
        Assert.Throws<InvalidDataException>(() => (Bundle with { HasManifest = false }).Validate(previous));
        Assert.Throws<InvalidDataException>(() => (Bundle with { Length = 0 }).Validate(previous));
        Assert.Throws<InvalidDataException>(() => (Bundle with { Name = "../" + Bundle.Name }).Validate(previous));
        Assert.Throws<InvalidDataException>(() => Bundle.Address("other.zip"));
        Assert.False(ReleaseBundle.IsDistribution(Bundle.Name, new Version(1, 2, 3, 4)));
        Assert.False(ReleaseBundle.IsDistribution("NMA2-1.2.3-symbols.zip", Bundle.Version));
        Assert.True(ReleaseBundle.IsDistribution("NMA2-1.2.3-linux-x64.AppImage", Bundle.Version));
        Assert.True(ReleaseBundle.IsDistribution("NMA2-1.2.3-linux-x64.zip", Bundle.Version));
        Assert.True(ReleaseBundle.IsDistribution("NMA2-1.2.3-win-x64-framework-dependent.zip", Bundle.Version));
    }

    [Fact]
    public void SignedManifestMustHaveOneExactEntry()
    {
        var expected = SHA256.HashData("abc"u8);
        var line = $"{Convert.ToHexString(expected)}  {Bundle.Name}\n";
        var other = line.Replace(Bundle.Name, "BUILD-DATA.txt", StringComparison.Ordinal);
        Assert.Equal(expected, ReleaseVerifier.GetChecksum(other + line, Bundle.Name));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.GetChecksum(other, Bundle.Name));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.GetChecksum(line + line, Bundle.Name));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.GetChecksum(line, Bundle.Name.ToLowerInvariant()));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.GetChecksum("z" + line[1..], Bundle.Name));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.GetChecksum(line + "broken\n", Bundle.Name));
    }

    [Fact]
    public async Task ExactPackageAndSignedBytesAreRequired()
    {
        using var server = new Server(req =>
        {
            Assert.Equal("https://github.com/v2029944-ui/NMA2/releases/download/v1.2.3/" + Bundle.Name,
                req.RequestUri!.AbsoluteUri);
            Assert.Null(req.Headers.Authorization);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("abc"u8.ToArray()) };
        });
        using var client = new HttpClient(server);
        using var output = new MemoryStream();
        await Bundle.DownloadPartAsync(client, Bundle.Name, output, CancellationToken.None);
        Assert.Equal("abc"u8.ToArray(), output.ToArray());
        output.Position = 0;
        await ReleaseBundle.CheckBytesAsync(output, SHA256.HashData("abc"u8), CancellationToken.None);
        output.Position = 0;
        await Assert.ThrowsAsync<CryptographicException>(() => ReleaseBundle.CheckBytesAsync(output,
            SHA256.HashData("abd"u8), CancellationToken.None));
        Assert.Equal(1, server.Calls);
    }

    [Fact]
    public async Task UntrustedRedirectOrOversizedResponseStopsBeforeWriting()
    {
        using var output = new MemoryStream();
        using var server = new Server(_ => new HttpResponseMessage(HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("https://example.invalid/file") },
        });
        using var first = new HttpClient(server);
        await Assert.ThrowsAsync<IOException>(() => Bundle.DownloadPartAsync(first, Bundle.Name, output, CancellationToken.None));
        Assert.Equal(1, server.Calls);
        using var large = new HttpClient(new Server(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[65537]),
        }));
        await Assert.ThrowsAsync<IOException>(() => Bundle.DownloadPartAsync(large, "SHA256SUMS.minisig", output, CancellationToken.None));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public async Task SignedReleaseAssetsStayOnPublicGitHubHosts()
    {
        using var output = new MemoryStream();
        using var server = new Server(req => req.RequestUri!.Host == "github.com"
            ? new HttpResponseMessage(HttpStatusCode.Redirect)
            {
                Headers = { Location = new Uri("https://release-assets.githubusercontent.com/test") },
            }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("manifest"u8.ToArray()) });
        using var client = new HttpClient(server);
        await Bundle.DownloadPartAsync(client, "SHA256SUMS", output, CancellationToken.None);
        Assert.Equal(2, server.Calls);
        Assert.Equal("manifest"u8.ToArray(), output.ToArray());
    }

    [Fact]
    public async Task IncompleteOrCancelledDownloadCannotSucceed()
    {
        using var output = new MemoryStream();
        using var server = new Server(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("ab"u8.ToArray()),
        });
        using var client = new HttpClient(server);
        await Assert.ThrowsAsync<IOException>(() => Bundle.DownloadPartAsync(client, Bundle.Name, output, CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Bundle.DownloadPartAsync(client, Bundle.Name, output, cancellation.Token));
        Assert.Equal(1, server.Calls);
        Assert.Equal("ab"u8.ToArray(), output.ToArray());
    }
}
