using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NexusMods.Backend;
using NexusMods.Sdk;

namespace NexusMods.UI.Tests;

public sealed class RuntimeDependencyLifetimeTests
{
    private sealed class Probe(Func<CancellationToken, ValueTask<Optional<RuntimeDependencyInformation>>> query) : IRuntimeDependency
    {
        public string DisplayName => "Probe";
        public string Description => "Offline check";
        public Uri Homepage => new("https://example.invalid/");
        public OSPlatform[] SupportedPlatforms => [OSPlatform.Windows, OSPlatform.Linux];
        public RuntimeDependencyType DependencyType => RuntimeDependencyType.Executable;
        public ValueTask<Optional<RuntimeDependencyInformation>> QueryInstallationInformation(CancellationToken cancellationToken) =>
            query(cancellationToken);
    }

    private sealed class Log : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<LogLevel> Levels { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Levels.Enqueue(logLevel);
        public void Dispose() { }
    }

    private static ServiceProvider Open(Log log, params Probe[] probes)
    {
        var services = new ServiceCollection().AddLogging(builder => builder.AddProvider(log))
            .AddRuntimeDependencies().RemoveAll<IRuntimeDependency>();
        foreach (var probe in probes) services.AddSingleton<IRuntimeDependency>(probe);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task StoppingTheHostCancelsTheProbeWithoutReportingAnErrorOrStartingTheNextOne()
    {
        using var log = new Log();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var next = 0;
        await using var services = Open(log, new Probe(async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return Optional<RuntimeDependencyInformation>.None;
        }), new Probe(_ =>
        {
            Interlocked.Increment(ref next);
            return ValueTask.FromResult(Optional<RuntimeDependencyInformation>.None);
        }));
        var host = Assert.IsAssignableFrom<BackgroundService>(services.GetRequiredService<IHostedService>());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await host.StartAsync(timeout.Token);
        await started.Task.WaitAsync(timeout.Token);
        await host.StopAsync(timeout.Token);
        Assert.True(host.ExecuteTask!.IsCanceled);
        Assert.Empty(log.Levels);
        Assert.Equal(0, next);
    }

    [Fact]
    public async Task ProbeFailureDoesNotHideMissingAndInstalledDependencies()
    {
        using var log = new Log();
        await using var services = Open(log,
            new Probe(_ => throw new IOException("Simulated probe failure")),
            new Probe(_ => ValueTask.FromResult(Optional<RuntimeDependencyInformation>.None)),
            new Probe(_ => ValueTask.FromResult(Optional<RuntimeDependencyInformation>.Create(new RuntimeDependencyInformation()))));
        var host = Assert.IsAssignableFrom<BackgroundService>(services.GetRequiredService<IHostedService>());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await host.StartAsync(timeout.Token);
        await host.ExecuteTask!.WaitAsync(timeout.Token);
        Assert.Equal(new[] { LogLevel.Error, LogLevel.Warning, LogLevel.Information }, log.Levels.ToArray());
    }
}
