using System.Diagnostics;
using System.Text;
using System.Text.Json;
using NexusMods.App.UI.Workbench;

namespace NexusMods.Features.Updates.Tests;

public sealed class ReleaseManifestTests
{
    // An independent test signature for sample.zip. Its private key was discarded.
    private const string PublicKey = "RWRGaXh0dXJlMSMB1luSUZBfNVndSgyK05GWsD+++OlVaoek0IfxoqI7";
    private const string Manifest = "07ae34140483e1f0732f69e9378e75b1cf5c4ba23918bba5ac7d6772d3937a70  sample.zip\n";
    private const string Signature =
        "untrusted comment: synthetic test fixture\n" +
        "RURGaXh0dXJlMbyxH3tLsHADaMlAIf3r6LCcr4rEZlabFwT0JZ1bEOUTvC/LeU5NXJN4Wvc/FFHgKCFIGClBpj/lG7MM1ZbteQ8=\n" +
        "trusted comment: NMA2 sample only\n" +
        "/XWX+u5ReJ6mSs1yHUI+WW+sWnYVsYHaa+XIpAFnbD7lwMS50LnWgU4vJ7nj1uO6ZREyWoVJLbZY8GrRuBo7Cw==\n";

    [Fact]
    public async Task AcceptsTheExactSignedManifest()
    {
        var response = await Verify(Manifest, Signature);
        Assert.Equal("verified\n", response);
    }

    [Fact]
    public async Task RejectsAChangedFileNameOrLineEnding()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Verify(Manifest.Replace("sample.zip", "other.zip", StringComparison.Ordinal), Signature));
        await Assert.ThrowsAsync<InvalidDataException>(() => Verify(Manifest.Replace("\n", "\r\n", StringComparison.Ordinal), Signature));
    }

    [Fact]
    public async Task RejectsAChangedAuthenticatedComment()
    {
        var edited = Signature.Replace("sample only", "edited", StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidDataException>(() => Verify(Manifest, edited));
    }

    private static async Task<string> Verify(string checksums, string signature)
    {
        var request = JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = ArchiveReview.Protocol,
            publicKey = PublicKey,
            checksums,
            signature,
        }, ArchiveReview.Json);
        using var process = new Process { StartInfo = ReviewWorker.StartInfo(ArchiveReview.Engine) };
        process.StartInfo.ArgumentList.Add("--verify-release");
        var result = await ReviewWorker.ExchangeAsync(process, request, 0, null, TimeSpan.FromSeconds(15), 32, CancellationToken.None);
        return Encoding.UTF8.GetString(result.Span);
    }
}
