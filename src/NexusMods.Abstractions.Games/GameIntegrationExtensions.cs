using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Abstractions.Games;

/// <summary>Validates static game identities before publishing a module. No discovery or database access.</summary>
public static class GameIntegrationExtensions
{
    private sealed record Entry(
        GameId Game,
        NexusModsGameId? Nexus,
        StoreIdentifiers? Stores,
        GamePreview? Preview,
        Func<IServiceProvider, StoreIdentifiers>? LegacyStores);

    /// <summary>Register a game with its stable identifiers. Used by built-in and external integrations.</summary>
    public static IServiceCollection AddGameIntegration<TGame>(this IServiceCollection services)
        where TGame : class, IGame, IGameData<TGame>
    {
        ArgumentNullException.ThrowIfNull(services);
        var nexus = TGame.NexusModsGameId;
        var stores = TGame.RegisteredStores;
        var preview = TGame.ReadOnlyPreview;
        var entry = new Entry(TGame.GameId, nexus.HasValue ? nexus.Value : null, stores, preview,
            stores is null ? static provider => provider.GetRequiredService<TGame>().StoreIdentifiers : null);
        if (entry.Game == default(GameId) || entry.Nexus == NexusModsGameId.DefaultValue ||
            string.IsNullOrWhiteSpace(TGame.DisplayName) ||
            preview is not null && (stores is null || preview.GameId != entry.Game || !string.Equals(preview.DisplayName, TGame.DisplayName, StringComparison.Ordinal)))
            throw new InvalidOperationException($"Missing or inconsistent identity for {typeof(TGame).FullName}.");

        Validate(Entries(services).Append(entry));
        services.AddSingleton(entry);
        services.TryAddSingleton<ValidatedCatalog>();
        if (preview is not null)
        {
            services.AddSingleton(new PreviewIdentity(entry.Game, entry.Nexus, stores!));
            return services.AddSingleton(provider =>
            {
                _ = provider.GetRequiredService<ValidatedCatalog>();
                return preview;
            });
        }

        services.AddSingleton<TGame>();
        services.AddSingleton<IGame>(GetGame);
        services.AddSingleton<IGameData>(GetGame);
        return services;

        static TGame GetGame(IServiceProvider provider)
        {
            _ = provider.GetRequiredService<ValidatedCatalog>();
            return provider.GetRequiredService<TGame>();
        }
    }

    /// <summary>Publish all the registrations together or leave the original services unchanged.</summary>
    public static IServiceCollection AddGameManifest<TManifest>(this IServiceCollection services)
        where TManifest : IGameManifest
    {
        ArgumentNullException.ThrowIfNull(services);
        if (TManifest.ApiVersion != 1) throw new NotSupportedException($"Game manifest API {TManifest.ApiVersion} is unsupported. Expected 1.");

        var additions = new ServiceCollection();
        TManifest.Register(additions);
        var games = Entries(additions).ToArray();
        var managed = games.Count(x => x.Preview is null);
        if (games.Length == 0 || managed != additions.Count(x => x.ServiceType == typeof(IGame)) ||
            managed != additions.Count(x => x.ServiceType == typeof(IGameData)) ||
            games.Length - managed != additions.Count(x => x.ServiceType == typeof(GamePreview)))
            throw new InvalidOperationException("Register at least one game using AddGameIntegration.");

        Validate(Entries(services).Concat(games));
        foreach (var descriptor in additions)
        {
            if (descriptor.ServiceType == typeof(ValidatedCatalog)) services.TryAdd(descriptor);
            else services.Add(descriptor);
        }
        return services;
    }

    // Persisted profiles can outlive a module. Keep identity separate from
    // installation discovery: a missing game on disk is still a known game.
    internal static (GameId? Id, bool Managed) Registration(this IServiceProvider provider, NexusModsGameId nexus)
    {
        foreach (var entry in provider.GetServices<Entry>())
            if (entry.Nexus == nexus) return (entry.Game, entry.Preview is null);

        // Older modules register IGameData directly.
        foreach (var game in provider.GetServices<IGameData>())
            if (game.NexusModsGameId == nexus) return (game.GameId, true);
        return (null, false);
    }

    internal static bool HasManagedGame(this IServiceProvider provider, GameId id)
    {
        foreach (var entry in provider.GetServices<Entry>())
            if (entry.Game == id) return entry.Preview is null;
        return provider.GetServices<IGameData>().Any(game => game.GameId == id);
    }

    private static IEnumerable<Entry> Entries(IServiceCollection services) =>
        services.Where(x => x.ServiceType == typeof(Entry)).Select(x => (Entry)x.ImplementationInstance!);

    private static void Validate(IEnumerable<Entry> entries)
    {
        var games = new HashSet<GameId>();
        var external = new HashSet<NexusModsGameId>();
        var products = new HashSet<(string Store, string Product)>();
        foreach (var entry in entries)
        {
            if (!games.Add(entry.Game) || entry.Nexus is { } nexusId && !external.Add(nexusId))
                throw new InvalidOperationException($"Duplicate game or Nexus Mods identifier for {entry.Game}.");
            if (entry.Stores is not { } ids) continue;
            if (ids.GameId != entry.Game) throw new InvalidOperationException("Store identity belongs to another game.");
            foreach (var id in ids.SteamAppIds) Add(nameof(ids.SteamAppIds), id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var id in ids.GOGProductIds) Add(nameof(ids.GOGProductIds), id.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var id in ids.EGSCatalogItemId) Add(nameof(ids.EGSCatalogItemId), id);
            foreach (var id in ids.XboxPackageIdentifiers) Add(nameof(ids.XboxPackageIdentifiers), id);
            foreach (var id in ids.OriginManifestIds) Add(nameof(ids.OriginManifestIds), id);
            foreach (var id in ids.EADesktopSoftwareIds) Add(nameof(ids.EADesktopSoftwareIds), id);
        }

        void Add(string store, string product)
        {
            if (string.IsNullOrWhiteSpace(product) || !string.Equals(product.Trim(), product, StringComparison.Ordinal) || !products.Add((store, product.ToUpperInvariant())))
                throw new InvalidOperationException($"Invalid or duplicate product identity in {store}.");
        }
    }

    // API v1 also permits instance-only store IDs. Validate those as one set before exposing
    // the first game to any locator. Static registrations do not require constructing any games.
    private sealed class ValidatedCatalog
    {
        public ValidatedCatalog(IServiceProvider provider, IEnumerable<Entry> entries) =>
            Validate(entries.Select(entry => entry.LegacyStores is null
                ? entry
                : entry with { Stores = entry.LegacyStores(provider) }));
    }
}
