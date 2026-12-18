using Microsoft.Extensions.DependencyInjection;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Abstractions.Games;

/// <summary>Validates game identities without constructing the games, scanning drives or opening a database.</summary>
public static class GameIntegrationExtensions
{
    private sealed record Entry(GameId Game, NexusModsGameId? Nexus);

    /// <summary>Register a game with its stable identifiers. Used by built-in and external integrations.</summary>
    public static IServiceCollection AddGameIntegration<TGame>(this IServiceCollection services)
        where TGame : class, IGame, IGameData<TGame>
    {
        ArgumentNullException.ThrowIfNull(services);
        var nexus = TGame.NexusModsGameId;
        var entry = new Entry(TGame.GameId, nexus.HasValue ? nexus.Value : null);
        if (entry.Game == default(GameId) || entry.Nexus == NexusModsGameId.DefaultValue ||
            string.IsNullOrWhiteSpace(TGame.DisplayName))
            throw new InvalidOperationException($"Missing identity for {typeof(TGame).FullName}.");
        CheckIdentity(services, entry);
        services.AddSingleton(entry);
        return services.AddGame<TGame>();
    }

    /// <summary>Stage all services before accepting a version 1 game manifest.</summary>
    public static IServiceCollection AddGameManifest<TManifest>(this IServiceCollection services)
        where TManifest : IGameManifest
    {
        ArgumentNullException.ThrowIfNull(services);
        if (TManifest.ApiVersion != 1) throw new NotSupportedException($"Game manifest API {TManifest.ApiVersion} is unsupported. Expected 1.");

        var additions = new ServiceCollection();
        TManifest.Register(additions);
        var games = additions.Where(x => x.ServiceType == typeof(Entry)).Select(x => x.ImplementationInstance).OfType<Entry>().ToArray();
        if (games.Length == 0 || games.Length != additions.Count(x => x.ServiceType == typeof(IGame)) ||
            games.Length != additions.Count(x => x.ServiceType == typeof(IGameData)))
            throw new InvalidOperationException("Register at least one game using AddGameIntegration.");

        foreach (var entry in games) CheckIdentity(services, entry);
        foreach (var descriptor in additions) services.Add(descriptor);
        return services;
    }

    private static void CheckIdentity(IServiceCollection services, Entry candidate)
    {
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType != typeof(Entry) || descriptor.ImplementationInstance is not Entry other) continue;
            if (other.Game == candidate.Game || candidate.Nexus.HasValue && other.Nexus == candidate.Nexus)
                throw new InvalidOperationException($"Duplicate game or Nexus Mods identifier for {candidate.Game}.");
        }
    }
}
