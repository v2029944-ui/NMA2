using JetBrains.Annotations;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Abstractions.Diagnostics;

/// <summary>
/// A diagnostic manager, which keeps track of all current diagnostics and refreshes them if necessary.
/// </summary>
[PublicAPI]
public interface IDiagnosticManager : IDisposable
{
    /// <summary>Observe progress and results, shared with other observers of the same profile.</summary>
    IObservable<DiagnosticCheck> ObserveCheck(LoadoutId loadoutId);

    /// <summary>Restart the active check, including its revision subscription.</summary>
    void Retry(LoadoutId loadoutId);

    /// <summary>
    /// Returns an observable stream of all diagnostics for a loadout.
    /// </summary>
    IObservable<Diagnostic[]> GetLoadoutDiagnostics(LoadoutId loadoutId);

    /// <summary>
    /// Returns the counts of the diagnostics per severity level.
    /// </summary>
    IObservable<(int NumSuggestions, int NumWarnings, int NumCritical)> CountDiagnostics(LoadoutId loadoutId);
}
