using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.StandardGameLocators.TestHelpers.StubbedGames;

namespace Nma2.Community;

// Build-time example only. A real integration supplies its own IGame and installer.
public sealed class GameManifest : IGameManifest
{
    public static int ApiVersion => 1;

    public static void Register(IServiceCollection services) => services.AddGameIntegration<StubbedGame>();
}
