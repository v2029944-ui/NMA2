using System.Diagnostics;
using CliWrap;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Loadouts;
using R3;

namespace NexusMods.Abstractions.Games;

/// <summary>
/// Marker interface for RunGameTool
/// </summary>
public interface IRunGameTool : ITool;

/// <summary>
/// A tool that launches the game, using first found installation.
/// </summary>
/// <typeparam name="T"></typeparam>
public class RunGameTool<T> : IRunGameTool
    where T : IGame
{
    private readonly ILogger<RunGameTool<T>> _logger;
    private readonly T _game;
    private readonly IProcessRunner _processRunner;
    private readonly IOSInterop _osInterop;

    /// <summary>
    /// Whether this tool should be started through the shell instead of directly.
    /// This allows tools to start their own console, allowing users to interact with it.
    /// </summary>
    protected virtual bool UseShell { get; set; } = false;

    /// <summary>
    /// Constructor
    /// </summary>
    public RunGameTool(IServiceProvider serviceProvider, T game)
    {
        _game = game;
        _logger = serviceProvider.GetRequiredService<ILogger<RunGameTool<T>>>();
        _processRunner = serviceProvider.GetRequiredService<IProcessRunner>();
        _osInterop = serviceProvider.GetRequiredService<IOSInterop>();
    }

    /// <inheritdoc />
    public IEnumerable<GameId> GameIds => [_game.GameId];

    /// <inheritdoc />
    public string Name => $"Run {_game.DisplayName}";

    /// <summary/>
    public virtual async Task Execute(Loadout.ReadOnly loadout, CancellationToken cancellationToken, string[]? commandLineArgs)
    {
        cancellationToken.ThrowIfCancellationRequested();
        commandLineArgs ??= [];
        _logger.LogInformation("Starting {Name}", Name);

        var program = await GetGamePath(loadout);
        var primaryFile = loadout.InstallationInstance.Locations.ToAbsolutePath(_game.GetPrimaryFile(loadout.InstallationInstance));

        if (OSInformation.Shared.IsLinux && program.Equals(primaryFile))
        {
            var locatorResult = loadout.InstallationInstance.LocatorResult;
            if (locatorResult.Store == GameStore.Steam)
            {
                await RunThroughSteam(locatorResult.StoreIdentifier, cancellationToken, commandLineArgs);
                return;
            }

            if (locatorResult.Store == GameStore.GOG)
            {
                await RunThroughHeroic("gog", locatorResult.StoreIdentifier, cancellationToken, commandLineArgs);
                return;
            }
        }

        var names = new HashSet<string>
        {
            program.FileName,
            program.GetFileNameWithoutExtension(),
            primaryFile.FileName,
            primaryFile.GetFileNameWithoutExtension(),
        };

        // In the case of a preloader, we need to wait for the actual game file to exit
        // before we completely exit this routine. So get a list of all the processes with a give
        // name at the start, after the preloader finishes find any other processes with the same set of
        // names, and then we wait for those to exit.

        // In the case of something like Skyrim this means we will start with loading skse64_loader.exe then
        // notice that SkyrimSE.exe is running and wait for that to exit.

        var existing = FindMatchingProcesses(names);

        if (UseShell)
        {
            _logger.LogInformation("Running {Program} through shell", program);
            await RunWithShellAsync(program, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            _ = await RunCommand(cancellationToken, commandLineArgs, program);
        }


        var maxProcessCount = 0;
        _logger.LogInformation("Waiting for processes to exit");
        while (true)
        {
            var newProcesses = FindMatchingProcesses(names);
            newProcesses.ExceptWith(existing);
            if (newProcesses.Count == 0)
                break;
            maxProcessCount = Math.Max(maxProcessCount, newProcesses.Count);
            await Task.Delay(2000, cancellationToken);
        }
        _logger.LogInformation("All {Count} processes have exited", maxProcessCount);

        _logger.LogInformation("Finished running {Program}", program);
    }

    private async Task<CommandResult> RunCommand(CancellationToken cancellationToken, string[] arguments, AbsolutePath program)
    {
        var command = new Command(program.ToString())
            .WithArguments(arguments)
            .WithWorkingDirectory(program.Parent.ToString());

        var result = await _processRunner.RunAsync(command, cancellationToken: cancellationToken);
        return result;
    }

    private async Task RunWithShellAsync(AbsolutePath program, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = program.ToString(),
                WorkingDirectory = program.Parent.ToString(),
                UseShellExecute = true,
                CreateNoWindow = false,
            },
        };

        await _processRunner.RunAsync(process, cancellationToken).ConfigureAwait(false);
        if (process.ExitCode != 0)
            _logger.LogWarning("Application closed with a non-zero exit code ({ExitCode}): {Application}", process.ExitCode, program);
    }

    private async Task RunThroughSteam(string appId, CancellationToken cancellationToken, string[] commandLineArgs)
    {
        if (!OSInformation.Shared.IsLinux) OSInformation.Shared.ThrowUnsupported();

        var timeout = TimeSpan.FromMinutes(5);

        // NOTE(erri120): This should be empty for most of the time. We want to wait until the reaper process for
        // the current starts, so we ignore every reaper process that already exists.
        var existingReaperProcesses = CollectProcessIds(Process.GetProcessesByName("reaper"), null);

        // Build the Steam URL with optional command line arguments
        // https://developer.valvesoftware.com/wiki/Steam_browser_protocol
        var steamUrl = $"steam://run/{appId}";
        if (commandLineArgs is { Length: > 0 })
        {
            var encodedArgs = commandLineArgs
                .Select(Uri.EscapeDataString)
                .Aggregate((a, b) => $"{a} {b}");
            steamUrl += $"//{encodedArgs}/";
        }

        _osInterop.OpenUri(new Uri(steamUrl));

        using var steam = await WaitForProcessToStart("steam", timeout, existingProcesses: null, cancellationToken).ConfigureAwait(false);
        if (steam is null) return;

        // NOTE(erri120): Reaper is a custom tool for cleaning up child processes
        // See https://github.com/sonic2kk/steamtinkerlaunch/wiki/Steam-Reaper for details.
        using var reaper = await WaitForProcessToStart("reaper", timeout, existingReaperProcesses, cancellationToken).ConfigureAwait(false);
        if (reaper is null) return;

        await reaper.WaitForExitAsync(cancellationToken);
    }

    private async Task RunThroughHeroic(string type, string productId, CancellationToken cancellationToken, string[] commandLineArgs)
    {
        Debug.Assert(OSInformation.Shared.IsLinux);

        // TODO: track process
        if (commandLineArgs.Length > 0)
            _logger.LogError("Heroic does not currently support command line arguments: https://github.com/Nexus-Mods/NexusMods.App/issues/2264 . " +
                             $"Args {string.Join(',', commandLineArgs)} were specified but will be ignored.");

        _osInterop.OpenUri(new Uri($"heroic://launch/{type}/{productId}"));
    }

    private async ValueTask<Process?> WaitForProcessToStart(
        string processName,
        TimeSpan timeout,
        HashSet<int>? existingProcesses,
        CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Waiting for process `{ProcessName}` to start within `{Timeout:g}` second(s)", processName, timeout);

        try
        {
            var start = DateTime.UtcNow;
            while (!cancellationToken.IsCancellationRequested && start + timeout > DateTime.UtcNow)
            {
                var processes = Process.GetProcessesByName(processName);
                Process? target = null;
                try
                {
                    target = processes.FirstOrDefault(x => existingProcesses == null || !existingProcesses.Contains(x.Id));
                    if (target != null) return target;
                }
                finally
                {
                    foreach (var item in processes)
                        if (!ReferenceEquals(item, target)) item.Dispose();
                }

                await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);
            }

            _logger.LogWarning("Process `{ProcessName}` failed to start within `{Timeout:g}` second(s)", processName, timeout);
            return null;
        }
        catch (TaskCanceledException)
        {
            return null;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Exception while waiting for process `{Process}` to start", processName);
            return null;
        }
    }

    private static HashSet<int> FindMatchingProcesses(HashSet<string> names) =>
        CollectProcessIds(Process.GetProcesses(), names);

    private static HashSet<int> CollectProcessIds(Process[] processes, HashSet<string>? names)
    {
        try
        {
            return processes.Where(p => names == null || names.Contains(p.ProcessName)).Select(p => p.Id).ToHashSet();
        }
        finally
        {
            foreach (var item in processes) item.Dispose();
        }
    }

    /// <summary>
    /// Returns the path to the main executable file for the game.
    /// </summary>
    /// <param name="loadout"></param>
    /// <param name="applyPlan"></param>
    /// <returns></returns>
    protected virtual ValueTask<AbsolutePath> GetGamePath(Loadout.ReadOnly loadout)
    {
        var primaryFile = loadout.InstallationInstance.Locations.ToAbsolutePath(_game.GetPrimaryFile(loadout.InstallationInstance));
        return new ValueTask<AbsolutePath>(primaryFile);
    }

    /// <inheritdoc />
    public IJobTask<ITool, Unit> StartJob(Loadout.ReadOnly loadout, IJobMonitor monitor, CancellationToken cancellationToken)
    {
        return monitor.Begin<ITool, Unit>(this, async _ =>
        {
            await Execute(loadout, cancellationToken, []);
            return Unit.Default;
        });
    }
}
