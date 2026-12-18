using JetBrains.Annotations;

namespace NexusMods.Sdk.Games;

/// <summary>Registries that distinguish an incomplete search from a successful empty result.</summary>
[PublicAPI]
public interface IGameDiscovery : IGameRegistry
{
    /// <summary>Read the current snapshot, retrying a previously incomplete search.</summary>
    GameDiscoveryResult DiscoverGames();
}
