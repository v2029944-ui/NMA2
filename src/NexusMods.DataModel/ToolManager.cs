using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.DataModel;

/// <summary>
/// Default implementation of <see cref="IToolManager"/>.
/// </summary>
public partial class ToolManager : IToolManager, IReviewedToolManager
{
    private readonly ILookup<GameId, ITool> _tools;
    private readonly ILogger<ToolManager> _logger;
    private readonly ISynchronizerService _syncService;

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying loadout {LoadoutId} on {GameName} {GameVersion}")]
    private partial void Applying(LoadoutId loadoutId, string gameName, NexusMods.Sdk.VanityVersion gameVersion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Running tool {ToolName} for loadout {LoadoutId} on {GameName} {GameVersion}")]
    private partial void Running(string toolName, LoadoutId loadoutId, string gameName, NexusMods.Sdk.VanityVersion gameVersion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Ingesting loadout {LoadoutId} from {GameName} {GameVersion}")]
    private partial void Ingesting(LoadoutId loadoutId, string gameName, NexusMods.Sdk.VanityVersion gameVersion);

    /// <summary>
    /// DI Constructor
    /// </summary>
    public ToolManager(ILogger<ToolManager> logger, IEnumerable<ITool> tools, ISynchronizerService syncService)
    {
        _logger = logger;
        _tools = tools.SelectMany(tool => tool.GameIds.Select(gameId => (gameId, tool)))
            .ToLookup(t => t.gameId, t => t.tool);
        _syncService = syncService;
    }

    /// <inheritdoc />
    public IEnumerable<ITool> GetTools(Loadout.ReadOnly loadout)
    {
        return _tools[loadout.Game.GameId];
    }

    /// <inheritdoc />
    public async Task<Loadout.ReadOnly> RunTool(
        ITool tool,
        Loadout.ReadOnly loadout,
        IJobMonitor monitor,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return await ExecuteAsync(tool, loadout, monitor, confirm: null, beforeStart: null, token).ConfigureAwait(false);
    }

    public Task RunReviewedAsync(ITool tool, Loadout.ReadOnly profile, IJobMonitor monitor,
        Func<PluginOrderPreview, Task<bool>> confirm, Func<GameInstallation, Task<bool>>? beforeStart, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(confirm);
        return ExecuteAsync(tool, profile, monitor, confirm, beforeStart, token);
    }

    private async Task<Loadout.ReadOnly> ExecuteAsync(ITool tool, Loadout.ReadOnly loadout, IJobMonitor monitor,
        Func<PluginOrderPreview, Task<bool>>? confirm, Func<GameInstallation, Task<bool>>? beforeStart, CancellationToken token)
    {
        async Task<bool> SynchronizeAsync(Loadout.ReadOnly profile)
        {
            if (confirm != null && _syncService is IReviewedOrderService interactive)
            {
                token.ThrowIfCancellationRequested();
                return await interactive.SynchronizeReviewedAsync(profile.LoadoutId, async order =>
                {
                    var accepted = await confirm(order).ConfigureAwait(false);
                    return accepted && !token.IsCancellationRequested;
                }).ConfigureAwait(false);
            }
            await _syncService.Synchronize(profile).ConfigureAwait(false);
            return true;
        }

        if (!tool.GameIds.Contains(loadout.Game.GameId)) throw new NotSupportedException("Tool does not support this game");

        if (_logger.IsEnabled(LogLevel.Information))
            Applying(loadout.LoadoutId, loadout.InstallationInstance.Game.DisplayName, loadout.GameVersion);
        if (!await SynchronizeAsync(loadout).ConfigureAwait(false)) return loadout.Rebase();
        var appliedLoadout = loadout.Rebase();
        if (beforeStart != null && !await beforeStart(appliedLoadout.InstallationInstance).ConfigureAwait(false)) return appliedLoadout;
        token.ThrowIfCancellationRequested();

        if (_logger.IsEnabled(LogLevel.Information))
            Running(tool.Name, appliedLoadout.LoadoutId, appliedLoadout.InstallationInstance.Game.DisplayName, appliedLoadout.GameVersion);
        await tool.StartJob(appliedLoadout, monitor, token);

        if (_logger.IsEnabled(LogLevel.Information))
            Ingesting(appliedLoadout.LoadoutId, appliedLoadout.InstallationInstance.Game.DisplayName, appliedLoadout.GameVersion);
        await SynchronizeAsync(appliedLoadout).ConfigureAwait(false);

        return appliedLoadout.Rebase();
    }
}
