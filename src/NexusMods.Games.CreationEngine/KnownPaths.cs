using System.Collections.Immutable;
using NexusMods.Paths;
using NexusMods.Sdk.Games;

namespace NexusMods.Games.CreationEngine;

public static class KnownPaths
{
    public static readonly GamePath Game = new(LocationId.Game, "");
    public static readonly GamePath Data = new(LocationId.Game, "Data");
    public static readonly GamePath SKSE64Loader = new(LocationId.Game, "skse64_loader.exe");
    public static readonly GamePath F4SELoader = new(LocationId.Game, "f4se_loader.exe");
    
    // Relative to both AppData/Local and Documents/My Games. Manual installs
    // have no store identifier, so use the distribution markers in the game root.
    internal static ImmutableDictionary<LocationId, AbsolutePath> Locations(
        IFileSystem fs, GameLocatorResult game, string folder, bool separateGog = false)
    {
        bool Matches(GameStore store, string marker) =>
            game.Store == store || (game.Store == GameStore.ManuallyAdded && (game.Path / marker).FileExists);
        if (separateGog && Matches(GameStore.GOG, "Galaxy64.dll")) folder += " GOG";
        else if (Matches(GameStore.EGS, "EOSSDK-Win64-Shipping.dll")) folder += " EPIC";
        else if (Matches(GameStore.XboxGamePass, "appxmanifest.xml")) folder += " MS";

        return new Dictionary<LocationId, AbsolutePath>
        {
            [LocationId.Game] = game.Path,
            [LocationId.AppData] = fs.GetKnownPath(KnownPath.LocalApplicationDataDirectory) / folder,
            [LocationId.Preferences] = fs.GetKnownPath(KnownPath.MyGamesDirectory) / folder,
        }.ToImmutableDictionary();
    }

    /// <summary>
    /// Common top level folders for use in the StopPatternInstaller.
    /// </summary>
    public static readonly string[] CommonTopLevelFolders =
    [
        "asi",
        "calientetools",
        "distantlod",
        "facegen",
        "fonts",
        "interface",
        "lodsettings",
        "lsdata",
        "menus",
        "meshes",
        "music",
        "scripts",
        "shaders",
        "sound",
        "strings",
        "textures",
        "tools",
        "trees",
        "video",
    ];
}
