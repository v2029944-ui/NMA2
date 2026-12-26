namespace NexusMods.Games.REEngine;

/// <summary>Supplied by the caller for this preview, never inferred from archive metadata.</summary>
public sealed record RePackageOrigin(string? GameKey, bool ExplicitSelection)
{
    public string? ModId { get; init; }
    public string? FileId { get; init; }
    public string? Variant { get; init; }
    public string? Version { get; init; }
}
