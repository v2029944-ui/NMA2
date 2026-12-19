using System.Diagnostics;
using System.Text;
using NexusMods.Features.Updates;

namespace NexusMods.UI.Tests;

public sealed class ReviewWorkerTests
{
    [Fact]
    public async Task AResponseCanUseTheExactLimitButNotOneByteMore()
    {
        var data = Encoding.UTF8.GetBytes(new string('x', 32769));
        using var input = new MemoryStream(data);
        await Assert.ThrowsAsync<InvalidDataException>(() => ReviewWorker.ReadAsync(input, 32768, default));
        input.Position = 0;
        Assert.Equal(data, (await ReviewWorker.ReadAsync(input, data.Length, default)).ToArray());
    }

    [Fact]
    public async Task UnsupportedProtocolIsDifferentFromMalformedOutput()
    {
        var output = """{"version":2,"packages":[],"totals":{"errors":0,"conflicts":0,"dependencies":0,"duplicates":0},"findings":[]}""";
        await Assert.ThrowsAsync<ReviewProtocolException>(() => ReviewWorker.ParseAsync(Encoding.UTF8.GetBytes(output), 1, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReviewWorker.ParseAsync("{"u8.ToArray(), 1, default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkerIsReapedOnTimeoutOrOversizedOutput(bool oversized)
    {
        using var worker = new Process
        {
            StartInfo = ReviewWorker.StartInfo(OperatingSystem.IsWindows() ? "powershell.exe" : "/bin/sh"),
        };
        if (OperatingSystem.IsWindows())
        {
            worker.StartInfo.ArgumentList.Add("-NoProfile");
            worker.StartInfo.ArgumentList.Add("-NonInteractive");
            worker.StartInfo.ArgumentList.Add("-Command");
            worker.StartInfo.ArgumentList.Add(oversized
                ? "[Console]::Out.Write(('x' * 8192)); [Console]::Out.Flush(); Start-Sleep -Seconds 60"
                : "Start-Sleep -Seconds 60");
        }
        else
        {
            worker.StartInfo.ArgumentList.Add("-c");
            worker.StartInfo.ArgumentList.Add(oversized ? "head -c 8192 /dev/zero; exec sleep 60" : "exec sleep 60");
        }
        using var failSafe = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task Run() => ReviewWorker.RunAsync(worker, ["example.zip"], null,
            oversized ? TimeSpan.FromSeconds(15) : TimeSpan.FromMilliseconds(350), 1024, failSafe.Token);
        if (oversized) await Assert.ThrowsAsync<InvalidDataException>(Run);
        else await Assert.ThrowsAsync<TimeoutException>(Run);
        Assert.True(worker.HasExited);
    }

    [Fact]
    public void IpcDoesNotPrettyPrint()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { version = 1, paths = new[] { "a.zip" } }, ArchiveReview.Json);
        Assert.DoesNotContain('\n', json);
    }
}
