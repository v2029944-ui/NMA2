using System.Collections.Immutable;
using DynamicData.Kernel;
using NexusMods.Abstractions.Diagnostics.Emitters;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Games.REEngine;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;

namespace NexusMods.Games.DragonsDogma2;

/// <summary>The stable integration identity. Only its display descriptor is published in preview builds.</summary>
public sealed class DragonsDogma2Game : IGame, IGameData<DragonsDogma2Game>
{
    public const string Key = "REEngine.DragonsDogma2";
    public const uint SteamAppId = 2054970;

    private DragonsDogma2Game() { }

    public static GameId GameId { get; } = GameId.From(Key);
    public static string DisplayName => "Dragon’s Dogma 2";
    public static Optional<Sdk.NexusModsApi.NexusModsGameId> NexusModsGameId => Sdk.NexusModsApi.NexusModsGameId.From(6234);

    public static StoreIdentifiers RegisteredStores { get; } = new(GameId) { SteamAppIds = [SteamAppId] };
    public static GamePreview ReadOnlyPreview { get; } = new(
        GameId, DisplayName, new EmbeddedResourceStreamFactory<DragonsDogma2Game>("DD2.Icon.png"),
        new EmbeddedResourceStreamFactory<DragonsDogma2Game>("DD2.Tile.png"));

    public static ReInstallDefinition Installation { get; } =
        new(Key, "1", SteamAppId, "DD2.exe", ["steam_api64.dll"], ["dinput8.dll"])
        {
            LayoutFiles = ["re_chunk_000.pak"],
        };

    public static ReGameDefinition Packages { get; } = new(Key, "reframework/autorun", "pak_mods")
    {
        RulesVersion = Installation.RulesVersion,
        ProtectedPakPrefixes = ["re_chunk_"],
    };

    public StoreIdentifiers StoreIdentifiers => RegisteredStores;
    public IStreamFactory IconImage => ReadOnlyPreview.IconImage;
    public IStreamFactory TileImage => ReadOnlyPreview.TileImage;

    public ImmutableDictionary<LocationId, AbsolutePath> GetLocations(IFileSystem fileSystem, GameLocatorResult gameLocatorResult)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentNullException.ThrowIfNull(gameLocatorResult);
        if (gameLocatorResult.Game.GameId != GameId) throw new ArgumentException("Wrong game.", nameof(gameLocatorResult));
        return ImmutableDictionary<LocationId, AbsolutePath>.Empty.Add(
            LocationId.Game, fileSystem.FromUnsanitizedFullPath(gameLocatorResult.Path.GetFullPath()));
    }

    public GamePath GetPrimaryFile(GameInstallation installation)
    {
        ArgumentNullException.ThrowIfNull(installation);
        if (installation.Game.GameId != GameId) throw new ArgumentException("Wrong game.", nameof(installation));
        return new GamePath(LocationId.Game, Installation.Executable);
    }

    ILibraryItemInstaller[] IGame.LibraryItemInstallers => [];
    IDiagnosticEmitter[] IGame.DiagnosticEmitters => [];
    public ILoadoutSynchronizer Synchronizer => throw new NotSupportedException("Preview only.");
    public ISortOrderManager SortOrderManager => throw new NotSupportedException("Preview only.");
}
