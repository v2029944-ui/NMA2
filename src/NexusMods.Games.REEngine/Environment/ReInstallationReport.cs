using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>A read-only explanation of an environment. This result grants no action rights.</summary>
public sealed record ReInstallationReport(
    ReInstallationEvidence Evidence,
    string GameKey,
    string RulesVersion,
    ReEvidenceStatus InstallationStatus,
    ReCapabilityDecisions Decisions)
{
    public string Root => Evidence.Root;
    public ReRootSelection? Selection => Evidence.Selection;
    public ReSteamCandidate? Steam => Evidence.Steam;
    public ReFileEvidence Executable => Evidence.Executable;
    public ImmutableArray<ReFileEvidence> RequiredFiles => Evidence.RequiredFiles;
    public ImmutableArray<ReFileEvidence> Loaders => Evidence.Loaders;
    public ImmutableArray<ReFileEvidence> LayoutFiles => Evidence.LayoutFiles;
}
