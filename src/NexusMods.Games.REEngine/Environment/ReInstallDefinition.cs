using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>Game-owned discovery facts. Paths use the installation root as their base.</summary>
public sealed record ReInstallDefinition(
    string GameKey,
    string RulesVersion,
    uint SteamAppId,
    string Executable,
    ImmutableArray<string> RequiredFiles,
    ImmutableArray<string> LoaderFiles)
{
    /// <summary>Nonempty installation markers inspected by metadata only. They cannot grant compatibility.</summary>
    public ImmutableArray<string> LayoutFiles { get; init; } = [];
}
