namespace NexusMods.Games.REEngine;

/// <summary>Untrusted display text. A homepage or an image requires a separate explicit action.</summary>
public sealed record RePackageMetadata
{
    public string? Name { get; init; }
    public string? Author { get; init; }
    public string? Version { get; init; }
    public string? Description { get; init; }
    public Uri? Homepage { get; init; }
    public RePackageEntry? Cover { get; init; }
}
