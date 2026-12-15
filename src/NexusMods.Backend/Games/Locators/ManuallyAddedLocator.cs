using System.Collections.Frozen;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Backend.Games.Locators;

internal sealed class ManuallyAddedLocator(IServiceProvider services) : IGameLocator, IManualGameFolders
{
    private readonly IConnection _connection = services.GetRequiredService<IConnection>();
    private readonly IFileSystem _fileSystem = services.GetRequiredService<IFileSystem>();
    private readonly SemaphoreSlim _gate = new(1);
    private readonly FrozenDictionary<NexusModsGameId, IGameData> _games = services
        .GetServices<IGameData>().Where(g => g.NexusModsGameId.HasValue)
        .GroupBy(g => g.NexusModsGameId.Value).ToFrozenDictionary(g => g.Key, g => g.First());

    private GameLocatorResult Describe(IGameData game, AbsolutePath path, string id) => new()
    {
        StoreIdentifier = id,
        LocatorIds = [],
        Store = GameStore.ManuallyAdded,
        Path = path,
        Game = game,
        Locator = this,
    };

    public IEnumerable<GameLocatorResult> Locate()
    {
        foreach (var entry in ManuallyAddedGame.All(_connection.Db))
            if (_games.TryGetValue(entry.GameId, out var game))
                yield return Describe(game, _fileSystem.FromUnsanitizedFullPath(entry.Path), entry.Id.ToString());
    }

    public async Task<GameFolderResult> RememberAsync(IGameData game, AbsolutePath folder)
    {
        // Only accept the exact directory that contains the integration's primary file.
        // Do not walk up the tree or recursively search a drive.
        if (!game.NexusModsGameId.HasValue || !_games.TryGetValue(game.NexusModsGameId.Value, out var registered) ||
            game.GameId != registered.GameId || !folder.DirectoryExists() ||
            Path.GetPathRoot(folder.ToString()) == folder.ToString())
            return new(GameFolderStatus.Invalid);

        var located = Describe(registered, folder, string.Empty);
        var candidate = new GameInstallation(located, GameLocations.Create(registered.GetLocations(folder.FileSystem, located)));
        var primary = registered.GetPrimaryFile(candidate);
        if (primary.LocationId != LocationId.Game || !candidate.Locations.ToAbsolutePath(primary).FileExists)
            return new(GameFolderStatus.Invalid, primary.Path.ToString());

        await _gate.WaitAsync();
        try
        {
            var registry = services.GetRequiredService<IGameRegistry>();
            if (registry.LocateGameInstallations().Any(i => i.Game.GameId == game.GameId ||
                    i.LocatorResult.Path == folder || folder.InFolder(i.LocatorResult.Path) || i.LocatorResult.Path.InFolder(folder)))
                return new(GameFolderStatus.AlreadyKnown);

            using var tx = _connection.BeginTransaction();
            _ = new ManuallyAddedGame.New(tx)
            {
                Path = folder.ToString(),
                GameId = registered.NexusModsGameId.Value,
                Version = "",
            };
            await tx.Commit();
            registry.ClearCache();
            return new(GameFolderStatus.Saved);
        }
        finally { _gate.Release(); }
    }

    public async Task<GameFolderResult> ForgetAsync(GameInstallation installation)
    {
        if (installation.LocatorResult.Locator != this) return new(GameFolderStatus.Invalid);
        await _gate.WaitAsync();
        try
        {
            var registry = services.GetRequiredService<IGameRegistry>();
            if (registry.TryGetMetadata(installation, out var metadata) &&
                (metadata.Contains(GameInstallMetadata.LastSyncedLoadoutId) ||
                 Loadout.FindByInstallation(metadata.Db, metadata).Any(p => p.LoadoutKind != LoadoutKind.Deleted)))
                return new(GameFolderStatus.InUse);

            var entry = ManuallyAddedGame.All(_connection.Db).FirstOrDefault(e =>
                e.Id.ToString() == installation.LocatorResult.StoreIdentifier &&
                e.Path == installation.LocatorResult.Path.ToString());
            if (entry.Id == default(EntityId)) return new(GameFolderStatus.Invalid);
            using var tx = _connection.BeginTransaction();
            tx.Delete(entry.Id, recursive: false);
            await tx.Commit();
            registry.ClearCache();
            return new(GameFolderStatus.Forgotten);
        }
        finally { _gate.Release(); }
    }
}
