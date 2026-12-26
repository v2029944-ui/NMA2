using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>Information from the local store adapter. Depot manifests are distinct from the build number.</summary>
public sealed record ReSteamCandidate(
    string Root,
    uint AppId,
    uint? BuildId,
    ImmutableArray<ulong> DepotManifests,
    ReEvidenceStatus Status = ReEvidenceStatus.Observed)
{
    /// <summary>Identity observed when the store associated this directory with the application.</summary>
    public RePhysicalObject? RootIdentity { get; init; }
}
