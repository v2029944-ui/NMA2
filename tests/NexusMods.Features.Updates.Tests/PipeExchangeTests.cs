using System.Diagnostics;

namespace NexusMods.Features.Updates.Tests;

public sealed class PipeExchangeTests
{
    [Fact]
    public async Task AnOversizedResponseStopsAWorkerThatNeverReadsItsInput()
    {
        using var process = CreateWorker(writeOutput: true);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Exchange(process, TimeSpan.FromSeconds(15), stop.Token));
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task ADeadlineUnblocksAFullInputPipe()
    {
        using var process = CreateWorker(writeOutput: false);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            Exchange(process, TimeSpan.FromMilliseconds(500), stop.Token));
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task CallerCancellationRemainsDistinctFromTheDeadline()
    {
        using var process = CreateWorker(writeOutput: false);
        using var stop = new CancellationTokenSource();
        var exchange = Exchange(process, TimeSpan.FromSeconds(15), stop.Token);
        stop.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exchange);
        Assert.Equal(stop.Token, error.CancellationToken);
        Assert.True(process.HasExited);
    }

    private static Task<ReadOnlyMemory<byte>> Exchange(Process process, TimeSpan timeout, CancellationToken token) =>
        ReviewWorker.ExchangeAsync(process, new byte[1024 * 1024], 1, null, timeout, 1024, token);

    private static Process CreateWorker(bool writeOutput)
    {
        var windows = OperatingSystem.IsWindows();
        var start = ReviewWorker.StartInfo(windows ? "powershell.exe" : "/bin/sh");
        if (windows)
        {
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-Command");
            start.ArgumentList.Add(writeOutput
                ? "[Console]::Out.Write(('x' * 131072)); [Console]::Out.Flush(); Start-Sleep -Seconds 60"
                : "Start-Sleep -Seconds 60");
        }
        else
        {
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(writeOutput ? "head -c 131072 /dev/zero; exec sleep 60" : "exec sleep 60");
        }

        return new Process { StartInfo = start };
    }
}
