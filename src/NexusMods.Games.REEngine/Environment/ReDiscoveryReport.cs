using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

public sealed record ReDiscoveryReport(
    long Generation,
    DateTimeOffset ObservedAt,
    ImmutableArray<ReInstallationReport> Candidates,
    ReInstallationReport? Selected,
    ReEvidenceStatus SelectionStatus);
