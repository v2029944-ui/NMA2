namespace NexusMods.Games.REEngine;

/// <summary>Both participants of a collision retain their original names and archive ordinals.</summary>
public sealed record RePackageIssue(
    string Code,
    RePackageSeverity Severity,
    RePackageEntry? Entry = null,
    RePackageEntry? Other = null);
