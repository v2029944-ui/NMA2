using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Sdk;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ProcessOwnershipTests(IServiceProvider services)
{
    private readonly IProcessRunner _runner = services.GetRequiredService<IProcessRunner>();

    private static Process Child(string file, string arguments = "") => new()
    {
        StartInfo = new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
        },
    };

    [Fact]
    public async Task CancellationBeforeStartDoesNotAttemptToExecuteTheProgram()
    {
        using var process = Child(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.exe"));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _runner.RunAsync(process, stop.Token));
        Assert.Equal(stop.Token, error.CancellationToken);
        Assert.Throws<InvalidOperationException>(() => process.Id);
    }

    [Fact]
    public async Task FailingStartPreservesTheOriginalError()
    {
        using var process = Child(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.exe"));
        await Assert.ThrowsAsync<Win32Exception>(() => _runner.RunAsync(process));
        Assert.Throws<InvalidOperationException>(() => process.Id);
    }

    [Fact]
    public async Task ExitCodeIsReadableByTheOwnerAfterCompletionAndLateCancellation()
    {
        using var process = Child("dotnet", "--version");
        using var stop = new CancellationTokenSource();
        await _runner.RunAsync(process, stop.Token).WaitAsync(TimeSpan.FromSeconds(30));
        stop.Cancel();
        Assert.True(process.HasExited);
        Assert.Equal(0, process.ExitCode);
    }

    [Fact]
    public async Task CancellationWaitsForTheStartedChildToExit()
    {
        using var process = OperatingSystem.IsWindows()
            ? Child(Path.Combine(Environment.SystemDirectory, "findstr.exe"), "nma2")
            : Child("/bin/cat");
        using var stop = new CancellationTokenSource();
        var operation = _runner.RunAsync(process, stop.Token);
        try
        {
            Assert.False(process.HasExited);
            stop.Cancel();
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.Equal(stop.Token, error.CancellationToken);
            Assert.True(process.HasExited);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.StandardInput.Close();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }
}
