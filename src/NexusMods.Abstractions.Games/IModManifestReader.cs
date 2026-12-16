using NexusMods.Hashing.xxHash3;
using NexusMods.Paths;
using NexusMods.Sdk.Games;

namespace NexusMods.Abstractions.Games;

/// <summary>Reads a game-defined module identity from a file in the local library.</summary>
public interface IModManifestReader
{
    bool Accepts(RelativePath path);
    ValueTask<ModManifest?> ReadAsync(Hash hash, CancellationToken cancellationToken);
}

public sealed record ModManifest(GameId Game, string Id, string Name, string Version);
