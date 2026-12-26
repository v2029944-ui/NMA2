namespace NexusMods.Abstractions.Games;

/// <summary>A local display row. Never a command, file system path or download URL.</summary>
public sealed record ArchiveInspectionLine(
    int Ordinal,
    string Name,
    string? Destination,
    long Bytes,
    string Role,
    ArchiveSection Section,
    string Explanation,
    string? Sha256)
{
    public int? RelatedOrdinal { get; init; }
    public string? RelatedName { get; init; }

    // Avoid including archive names in diagnostics emitted by controls.
    public override string ToString() => Section.ToString();
}
