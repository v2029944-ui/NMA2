using System.Collections.Immutable;

namespace NexusMods.Abstractions.Games;

/// <summary>Local display data only. A physical installation cannot be reconstructed from this report.</summary>
public sealed record GameInspection(
    DateTimeOffset CheckedAt,
    ImmutableArray<string> Candidates,
    string? Selected,
    string Status,
    string Version,
    ImmutableArray<InspectionFact> Capabilities,
    ImmutableArray<InspectionFact> Details,
    ImmutableArray<InspectionFact> Fingerprints)
{
    /// <summary>True only when an installation is selected and its executable has no version. Defaults to false.</summary>
    public bool IsVersionMissing { get; init; }

    public override string ToString() => nameof(GameInspection);
}
