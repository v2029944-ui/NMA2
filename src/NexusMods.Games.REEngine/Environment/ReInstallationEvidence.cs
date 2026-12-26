using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>All paths for the same installation use one resolved root. File names are root-relative.</summary>
public sealed record ReInstallationEvidence(
    string Root,
    ReEvidenceStatus RootStatus,
    ReRootSelection? Selection,
    ReSteamCandidate? Steam,
    ReFileEvidence Executable,
    ImmutableArray<ReFileEvidence> RequiredFiles,
    ImmutableArray<ReFileEvidence> Loaders,
    RePakMode? PakMode = null)
{
    public ImmutableArray<ReFileEvidence> LayoutFiles { get; init; } = [];
}
