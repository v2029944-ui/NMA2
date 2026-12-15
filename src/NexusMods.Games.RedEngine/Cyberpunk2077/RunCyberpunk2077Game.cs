using NexusMods.Paths;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Games.RedEngine.Cyberpunk2077;

public class RunCyberpunk2077Game(IServiceProvider provider, Cyberpunk2077Game game) : RunGameTool<Cyberpunk2077Game>(provider, game)
{
    public override Task Execute(Loadout.ReadOnly loadout, CancellationToken cancellationToken, string[]? commandLineArgs)
    {
        var directory = loadout.InstallationInstance.Locations.ToAbsolutePath(Constants.RedModInstallFolder);
        var args = SelectArguments(commandLineArgs, HasRedMods(directory));
        return base.Execute(loadout, cancellationToken, args);
    }

    internal static string[] SelectArguments(string[]? arguments, bool modded)
    {
        arguments ??= [];
        return modded && !arguments.Contains("-modded", StringComparer.OrdinalIgnoreCase)
            ? [.. arguments, "-modded"]
            : arguments;
    }

    private static bool HasRedMods(AbsolutePath directory)
    {
        try
        {
            return directory.DirectoryExists() && directory.EnumerateDirectories(recursive: false)
                .Any(mod => mod.Combine("info.json").FileExists);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
