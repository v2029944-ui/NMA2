using NexusMods.Hashing.xxHash3;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>Render the actual configuration together with its explanation.</summary>
public interface IPluginOrderSource : IIntrinsicFile
{
    Task<(byte[]? Content, PluginPosition[] Positions)> DescribeAsync(Loadout.ReadOnly loadout,
        IReadOnlyDictionary<GamePath, SyncNode> files, IReadOnlyDictionary<GamePath, Hash> previous, byte[]? current);
}
