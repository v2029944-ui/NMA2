using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Backend.Games;

[UsedImplicitly(ImplicitUseKindFlags.InstantiatedNoFixedConstructorSignature)]
internal class GameRegistry : IGameDiscovery
{
    private readonly ILogger _logger;
    private readonly IConnection _connection;

    private readonly Lazy<IGameLocator[]> _locators;
    private readonly Lock _lock = new();

    private GameDiscoveryResult? _cachedInstallations;

    public GameRegistry(IServiceProvider serviceProvider)
    {
        _logger = serviceProvider.GetRequiredService<ILogger<GameRegistry>>();
        _connection = serviceProvider.GetRequiredService<IConnection>();
        _locators = new Lazy<IGameLocator[]>(() => serviceProvider.GetServices<IGameLocator>().ToArray());
    }

    public void ClearCache()
    {
        lock (_lock) _cachedInstallations = null;
    }

    // Lookups from profiles must not trigger another disk scan for every row on a failed drive.
    public ImmutableArray<GameInstallation> LocateGameInstallations() =>
        DiscoverGames(retryIncomplete: false).Installations;

    public GameDiscoveryResult DiscoverGames() => DiscoverGames(retryIncomplete: true);

    private GameDiscoveryResult DiscoverGames(bool retryIncomplete)
    {
        lock (_lock)
        {
            if (_cachedInstallations is { } cached && (!retryIncomplete || !cached.HasErrors)) return cached;

            var hasErrors = false;
            var results = new List<GameInstallation>();

            _logger.LogDebug("Using {Count} game locators", _locators.Value.Length);
            foreach (var locator in _locators.Value)
            {
                try
                {
                    foreach (var locatorResult in locator.Locate())
                    {
                        try
                        {
                            var resolvedLocations = locatorResult.Game.GetLocations(locatorResult.Path.FileSystem, locatorResult);
                            var gameLocations = GameLocations.Create(resolvedLocations);

                            var installation = new GameInstallation(locatorResult, gameLocations);
                            results.Add(installation);

                            if (_logger.IsEnabled(LogLevel.Information))
                            {
                                var locatorIds = string.Join(", ", installation.LocatorResult.LocatorIds
                                    .Select(x => x.Value)
                                    .Order(StringComparer.OrdinalIgnoreCase));

                                _logger.LogInformation("Found game installation for '{Game}' installed using '{Store}' at '{Path}' with locator IDs {LocatorIds}", installation.Game.DisplayName, installation.LocatorResult.Store, installation.LocatorResult.Path, locatorIds);
                            }
                        }
                        catch (Exception e)
                        {
                            hasErrors = true;
                            _logger.LogError(e, "Exception while locating a game with locator {Locator}", locator.GetType());
                        }
                    }
                }
                catch (Exception e)
                {
                    hasErrors = true;
                    _logger.LogError(e, "Exception while locating games with locator {Locator}", locator.GetType());
                }
            }

            var installations = results.ToImmutableArray();
            var snapshot = new GameDiscoveryResult(installations, hasErrors);
            _cachedInstallations = snapshot;

            _logger.LogInformation("Found {Count} game installations", installations.Length);
            return snapshot;
        }
    }

    public bool TryGetGameInstallation(Loadout.ReadOnly loadout, [NotNullWhen(true)] out GameInstallation? gameInstallation)
    {
        var metadata = loadout.Installation;
        foreach (var installation in LocateGameInstallations())
        {
            if (installation.Game.NexusModsGameId != metadata.GameId) continue;
            if (!Matches(installation, metadata)) continue;

            gameInstallation = installation;
            return true;
        }

        gameInstallation = null;
        return false;
    }

    // Two manually registered copies of the same game must never share an index.
    // Store-managed installations retain the upstream location lookup after moves.
    private static bool Matches(GameInstallation installation, GameInstallMetadata.ReadOnly metadata) =>
        metadata.Store == installation.LocatorResult.Store &&
        (metadata.Store != GameStore.ManuallyAdded ||
         installation.Locations[LocationId.Game].Path.ToString().Equals(metadata.Path,
             OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    public bool TryGetMetadata(GameInstallation installation, out GameInstallMetadata.ReadOnly result)
    {
        // TODO: use game id instead of nexus mods game id
        var gameId = installation.Game.NexusModsGameId;
        if (!gameId.HasValue)
        {
            result = default(GameInstallMetadata.ReadOnly);
            return false;
        }

        var allMetadata = GameInstallMetadata.FindByGameId(_connection.Db, gameId.Value);
        foreach (var metadata in allMetadata)
        {
            if (!Matches(installation, metadata)) continue;
            result = metadata;
            return true;
        }

        result = default(GameInstallMetadata.ReadOnly);
        return false;
    }
}
