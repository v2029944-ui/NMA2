using System.Collections.Frozen;
using System.Reactive.Linq;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Abstractions.Diagnostics.Emitters;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;
using GameInstallMetadata = NexusMods.Sdk.Games.GameInstallMetadata;

namespace NexusMods.DataModel.Diagnostics;

[UsedImplicitly]
internal sealed partial class DiagnosticManager : IDiagnosticManager
{
    [LoggerMessage(Level = LogLevel.Trace, Message = "Emitter {Emitter} took {Duration} ms")]
    private static partial void LogTiming(ILogger logger, Type emitter, double duration);

    private readonly ILogger<DiagnosticManager> _logger;
    private readonly DiagnosticMonitor _monitor;

    public DiagnosticManager(ILogger<DiagnosticManager> logger, IConnection connection)
    {
        _logger = logger;
        _monitor = new DiagnosticMonitor(
            id => ProfileRevisions.Observe(connection, id),
            (id, token) => Task.Run(async () =>
            {
                var loadout = Loadout.Load(connection.Db, id);
                if (!loadout.IsValid() || loadout.LoadoutKind == LoadoutKind.Deleted) return null;
                return await DiagnoseAsync(loadout, token).ConfigureAwait(false);
            }, token),
            logger);
    }

    public IObservable<DiagnosticCheck> ObserveCheck(LoadoutId loadoutId) => _monitor.Observe(loadoutId);

    public void Retry(LoadoutId loadoutId) => _monitor.Retry(loadoutId);

    public IObservable<Diagnostic[]> GetLoadoutDiagnostics(LoadoutId loadoutId) =>
        ObserveCheck(loadoutId).Where(check => check.Status == DiagnosticStatus.Succeeded)
            .Select(check => check.Diagnostics.ToArray());

    public IObservable<(int NumSuggestions, int NumWarnings, int NumCritical)> CountDiagnostics(LoadoutId loadoutId) =>
        ObserveCheck(loadoutId).Select(check => check.Counts()).DistinctUntilChanged();

    private async Task<Diagnostic[]> DiagnoseAsync(Loadout.ReadOnly loadout, CancellationToken token)
    {
        var game = loadout.InstallationInstance.GetGame();
        var synchronizer = game.Synchronizer;
        var installation = loadout.Installation;
        var lastScanned = synchronizer.GetLastScannedDiskState(installation);
        token.ThrowIfCancellationRequested();
        var previous = GameInstallMetadata.LastSyncedLoadoutTransaction.TryGetValue(installation, out _)
            ? synchronizer.GetPreviouslyAppliedDiskState(installation)
            : lastScanned;
        token.ThrowIfCancellationRequested();
        var tree = synchronizer.BuildSyncTree(lastScanned, previous, loadout);
        synchronizer.ProcessSyncTree(tree);
        var syncTree = tree.ToFrozenDictionary();
        List<Diagnostic> diagnostics = [];

        await Parallel.ForEachAsync(game.DiagnosticEmitters.OfType<ILoadoutDiagnosticEmitter>(), token, async (emitter, ct) =>
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                await foreach (var diagnostic in emitter.Diagnose(loadout, syncTree, ct).ConfigureAwait(false))
                {
                    lock (diagnostics) diagnostics.Add(diagnostic);
                }
            }
            finally
            {
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                    LogTiming(_logger, emitter.GetType(), elapsed.TotalMilliseconds);
                }
            }
        }).ConfigureAwait(false);

        token.ThrowIfCancellationRequested();
        return diagnostics.OrderByDescending(x => x.Severity).ThenBy(x => x.Id).ToArray();
    }

    public void Dispose() => _monitor.Dispose();
}
