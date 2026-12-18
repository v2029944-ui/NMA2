using System.Collections.Immutable;
using JetBrains.Annotations;

namespace NexusMods.Sdk.Games;

/// <summary>A snapshot of discovery. A failed locator must not discard other installations.</summary>
[PublicAPI]
public readonly record struct GameDiscoveryResult(ImmutableArray<GameInstallation> Installations, bool HasErrors);
