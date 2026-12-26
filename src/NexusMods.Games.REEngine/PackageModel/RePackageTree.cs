namespace NexusMods.Games.REEngine;

/// <summary>
/// An archive snapshot, including duplicate names and explicit directories.
/// A failed scan can retain partial evidence. Completeness alone grants no permission.
/// </summary>
public sealed record RePackageTree(string? Sha256, IReadOnlyList<RePackageEntry> Entries, bool Complete)
{
    public IReadOnlyList<RePackageEntry> Entries { get; } = Array.AsReadOnly(Entries.ToArray());
}
