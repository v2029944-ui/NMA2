namespace NexusMods.Games.REEngine;

/// <summary>Evidence from a single file read. A version resource alone cannot identify the file.</summary>
public sealed record ReFileEvidence(
    string Path,
    ReEvidenceStatus Status,
    string? Sha256 = null,
    string? Version = null,
    RePhysicalObject? Identity = null)
{
    public long? Length { get; init; }
}
