using System.Diagnostics;
using Xunit;

namespace NexusMods.Features.Updates.Tests;

public sealed class PreviewWorkerStreamingTests
{
    private sealed class Milestone(Action? cancel = null) : IProgress<int>
    {
        private int _value;

        internal int Value => Volatile.Read(ref _value);

        public void Report(int value)
        {
            Volatile.Write(ref _value, value);
            cancel?.Invoke();
        }
    }

    [Fact]
    public async Task CancellationAfterEightMiBOfOutputReapsTheWorkerWithABlockedInputPipe()
    {
        using var worker = StartInfo(abort: false);
        using var cancellation = new CancellationTokenSource();
        var milestone = new Milestone(cancellation.Cancel);
        var exchange = ReviewWorker.ExchangeAsync(worker, new byte[1024 * 1024], 1, milestone, TimeSpan.FromSeconds(20),
            ReviewWorker.ResponseLimit, cancellation.Token);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exchange);
        Assert.Equal(1, milestone.Value);
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.True(worker.HasExited);
    }

    [Fact]
    public async Task AWorkerAbortingAfterEightMiBOfOutputCannotReturnAPartialSuccess()
    {
        using var worker = StartInfo(abort: true);
        var milestone = new Milestone();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ReviewWorker.ExchangeAsync(worker, [], 1, milestone, TimeSpan.FromSeconds(20),
                ReviewWorker.ResponseLimit, CancellationToken.None));
        Assert.Equal(1, milestone.Value);
        Assert.True(worker.HasExited);
        Assert.Equal(7, worker.ExitCode);
    }

    // No standard input is consumed. Send the progress signal on the other pipe only
    // after the first 8 MiB have been written. No wall-clock delay triggers cancellation.
    private static Process StartInfo(bool abort)
    {
        var windows = OperatingSystem.IsWindows();
        var info = ReviewWorker.StartInfo(windows ? "powershell.exe" : "/bin/sh");
        if (windows)
        {
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-NonInteractive");
            info.ArgumentList.Add("-Command");
            var finish = abort ? "exit 7" : "$stream.Write($chunk,0,$chunk.Length); $stream.Flush(); Start-Sleep -Seconds 30";
            info.ArgumentList.Add(
                "$ErrorActionPreference='Stop'; try { $stream=[Console]::OpenStandardOutput(); $chunk=[byte[]]::new(8388608); " +
                "$stream.Write($chunk,0,$chunk.Length); $stream.Flush(); [Console]::Error.WriteLine('progress 1'); " +
                "[Console]::Error.Flush(); " + finish +
                " } catch { [Console]::Error.WriteLine($_.Exception.ToString()); [Console]::Error.WriteLine($_.ScriptStackTrace); exit 8 }");
        }
        else
        {
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add("set -eu; head -c 8388608 /dev/zero; printf 'progress 1\\n' >&2; " +
                                  (abort ? "exit 7" : "head -c 8388608 /dev/zero; exec sleep 30"));
        }

        return new Process { StartInfo = info };
    }
}
