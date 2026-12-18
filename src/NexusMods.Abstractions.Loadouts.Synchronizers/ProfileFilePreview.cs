namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>Summary bound to both the exact file and the selected profile at preview time.</summary>
public sealed record ProfileFilePreview(
    string Name,
    string Game,
    int Mods,
    int DisabledItems,
    int Priorities,
    int SortEntries,
    int Changes,
    string Fingerprint);
