using NexusMods.Hashing.xxHash3;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>A game configuration derived from the enabled, winning files in a profile.</summary>
public interface IIntrinsicFile
{
    GamePath Path { get; }

    /// <summary>Render before the first disk change. Return null to leave an unrelated file alone.</summary>
    Task<byte[]?> RenderAsync(Loadout.ReadOnly loadout, IReadOnlyDictionary<GamePath, SyncNode> files,
        IReadOnlyDictionary<GamePath, Hash> previouslyManaged, byte[]? current);
}
