using Microsoft.Extensions.DependencyInjection;

namespace NexusMods.Abstractions.Games;

/// <summary>Entry point for a trusted game integration compiled with the application.</summary>
public interface IGameManifest
{
    /// <summary>Version of the NMA2 game registration contract implemented by this module.</summary>
    static abstract int ApiVersion { get; }

    /// <summary>Register games and their services on a fresh collection before the host is built.</summary>
    static abstract void Register(IServiceCollection services);
}
