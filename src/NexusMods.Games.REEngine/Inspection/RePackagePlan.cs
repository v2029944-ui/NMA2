using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>
/// Results of inspecting an archive in isolation. Completeness describes evidence only.
/// No decision about the game installation, profiles, code consent or permission to write is made here.
/// </summary>
public sealed record RePackagePlan(
    string? GameKey,
    string? RulesVersion,
    string? Sha256,
    string? Wrapper,
    bool Complete,
    RePackageOrigin? Origin,
    ImmutableArray<RePlannedEntry> Items,
    ImmutableArray<RePackageIssue> Issues,
    RePackageMetadata Metadata)
{
    public bool HasLua => Items.Any(i => i.Role == RePackageRole.Lua);
    public bool HasPak => Items.Any(i => i.Role == RePackageRole.Pak);
    public bool HasBlockingIssues => !Complete || Issues.Any(i => i.Severity != RePackageSeverity.Warning);
}
