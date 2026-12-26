using System.Collections.Immutable;

namespace NexusMods.Abstractions.Games;

/// <summary>Read-only, relative display data. It has no library, profile, installation or import handles.</summary>
public sealed class ArchiveInspection
{
    public Guid Id { get; } = Guid.NewGuid();
    public required string Name { get; init; }
    public required string Status { get; init; }
    public string? PrimaryMessage { get; init; }
    public required bool Complete { get; init; }
    public required string ReasonCode { get; init; }
    public string? Sha256 { get; init; }
    public int? DeclaredCount { get; init; }
    public long? SourceBytes { get; init; }
    public long? ExpandedBytes { get; init; }
    public string? Author { get; init; }
    public string? Version { get; init; }
    public string? Description { get; init; }
    public Uri? Homepage { get; init; }
    public ImmutableArray<InspectionFact> Information { get; init; } = [];
    public ImmutableArray<ArchiveInspectionLine> Lines { get; init; } = [];
    public ArchiveCover? Cover { get; init; }
}
