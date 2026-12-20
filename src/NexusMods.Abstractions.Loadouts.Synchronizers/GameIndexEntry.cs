using NexusMods.Sdk.Games;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

public sealed record GameIndexEntry(
    GamePath Path,
    GameFileFingerprint? Indexed,
    GameFileFingerprint? Actual,
    GameFileFingerprint? Expected,
    GameIndexOrigin Origin,
    bool ProfileOwned,
    DateTimeOffset? Modified)
{
    public GameIndexChange Change => (Indexed, Actual) switch
    {
        (null, not null) => GameIndexChange.Added,
        (not null, null) => GameIndexChange.Removed,
        _ => Indexed == Actual ? GameIndexChange.Unchanged : GameIndexChange.Changed,
    };
}
