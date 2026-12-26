using Microsoft.Extensions.DependencyInjection;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Abstractions.Games;

internal static partial class GameWriteGuard
{
    private static string ReadOnly => UiText.GameChangesUnavailable;

    internal static void RequireWritable(this IServiceProvider services, GameInstallation installation)
    {
        foreach (var preview in services.GetServices<PreviewIdentity>())
            if (preview.Matches(installation)) throw new InvalidOperationException(ReadOnly);

        var game = installation.Game;
        if (!game.NexusModsGameId.HasValue) throw new InvalidOperationException(ReadOnly);
        var registration = services.Registration(game.NexusModsGameId.Value);
        if (!registration.Managed || registration.Id != game.GameId) throw new InvalidOperationException(ReadOnly);
    }

    internal static void RequireWritable(this IServiceProvider services, GameId? game)
    {
        if (game is { } target && !services.HasManagedGame(target)) throw new InvalidOperationException(ReadOnly);
    }

    internal static void RequireWritable(this IServiceProvider services, Loadout.ReadOnly profile)
    {
        if (!services.Registration(profile.Installation.GameId).Managed) throw new InvalidOperationException(ReadOnly);
    }
}
