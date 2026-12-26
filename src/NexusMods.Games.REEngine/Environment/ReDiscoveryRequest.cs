using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

public sealed record ReDiscoveryRequest(
    ImmutableArray<ReSteamCandidate> SteamCandidates,
    string? ManualRoot = null,
    ReRootSelection? PreviousSelection = null,
    long Generation = 0);
