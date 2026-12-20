using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NexusMods.Sdk;

namespace NexusMods.Backend.RuntimeDependency;

internal partial class RuntimeDependencyChecker : BackgroundService
{
    private readonly ILogger _logger;
    private readonly IRuntimeDependency[] _runtimeDependencies;

    public RuntimeDependencyChecker(IServiceProvider serviceProvider)
    {
        _logger = serviceProvider.GetRequiredService<ILogger<RuntimeDependencyChecker>>();
        _runtimeDependencies = serviceProvider.GetServices<IRuntimeDependency>().ToArray();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Name}: {Information}")]
    private static partial void LogFound(ILogger logger, string name, RuntimeDependencyInformation information);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Name}: couldn't query information")]
    private static partial void LogMissing(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Name}: exception while querying information")]
    private static partial void LogFailed(ILogger logger, string name, Exception error);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        foreach (var dep in _runtimeDependencies)
        {
            stoppingToken.ThrowIfCancellationRequested();
            try
            {
                var information = await dep.QueryInstallationInformation(stoppingToken).ConfigureAwait(false);
                if (information.HasValue)
                {
                    LogFound(_logger, dep.DisplayName, information.Value);
                }
                else
                {
                    LogMissing(_logger, dep.DisplayName);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
            {
                LogFailed(_logger, dep.DisplayName, e);
            }
        }
    }
}
