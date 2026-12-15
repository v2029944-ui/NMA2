using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Paths;
using NexusMods.Sdk.Games;

namespace NexusMods.StandardGameLocators.TestHelpers;

public class UniversalStubbedGameLocator<TGame> : IGameLocator, IDisposable
    where TGame : IGame
{
    private readonly TemporaryPath _path;
    private readonly TemporaryPath _userData;
    private readonly IFileSystem _isolated;
    private readonly TGame _game;
    private readonly GameStore[] _stores;

    public LocatorId[] LocatorIds { get; set; } = [LocatorId.From("StubbedGameState.zip")];

    public UniversalStubbedGameLocator(
        IServiceProvider serviceProvider,
        IFileSystem fileSystem,
        TemporaryFileManager fileManager,
        Dictionary<RelativePath, byte[]>? gameFiles = null,
        GameStore[]? stores = null)
    {
        _stores = stores ?? [GameStore.Unknown];
        _path = fileManager.CreateFolder(typeof(TGame).Name);
        // Even a stub game can have locations outside the game directory.
        // Never index the developer's real settings or saves in a test.
        _userData = fileManager.CreateFolder("StubUserData");
        var data = _userData.Path;
        _isolated = fileSystem.CreateOverlayFileSystem([], new Dictionary<KnownPath, AbsolutePath>
        {
            [KnownPath.HomeDirectory] = data,
            [KnownPath.ApplicationDataDirectory] = data.Combine("Roaming"),
            [KnownPath.LocalApplicationDataDirectory] = data.Combine("Local"),
            [KnownPath.MyDocumentsDirectory] = data.Combine("Documents"),
            [KnownPath.MyGamesDirectory] = data.Combine("Documents/My Games"),
            [KnownPath.CommonApplicationDataDirectory] = data.Combine("Shared"),
        }, false);
        if (!_isolated.GetKnownPath(KnownPath.LocalApplicationDataDirectory).InFolder(data))
            throw new InvalidOperationException("Game fixture data is not isolated");
        _game = serviceProvider.GetRequiredService<TGame>();

        if (gameFiles is null) return;
        foreach (var gameFile in gameFiles)
        {
            var gameFilePath = _path.Path.Combine(gameFile.Key);
            using var stream = fileSystem.CreateFile(gameFilePath);
            stream.Write(gameFile.Value, 0, gameFile.Value.Length);
        }
    }

    public IEnumerable<GameLocatorResult> Locate()
    {
        foreach (var store in _stores)
        {
            yield return new GameLocatorResult
            {
                Game = _game,
                Locator = this,
                LocatorIds = store == GameStore.ManuallyAdded ? [] : [..LocatorIds],
                Store = store,
                Path = _path.Path.WithFileSystem(_isolated),
                StoreIdentifier = LocatorIds[0].Value,
            };
        }
    }

    public void Dispose()
    {
        _path.Dispose();
        _userData.Dispose();
    }
}
