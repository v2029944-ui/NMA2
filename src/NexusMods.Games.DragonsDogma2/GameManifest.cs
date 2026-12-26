using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Logging;
using NexusMods.Games.DragonsDogma2;

namespace Nma2.Community;

/// <summary>Compiled only when the application explicitly references this trusted prototype.</summary>
public sealed class GameManifest : IGameManifest
{
    internal delegate IReadOnlyList<string> PreviewSteamRoots();

    public static int ApiVersion => 1;

    public static void Register(IServiceCollection services)
    {
        services.AddGameIntegration<DragonsDogma2Game>();
        services.TryAddSingleton<ArchiveCheckDiagnostics>();
        services.TryAddSingleton<PreviewSteamRoots>(_ => DragonsDogma2Preview.GetSteamRoots);
        services.AddSingleton<GamePreviewSession>(provider => new DragonsDogma2Preview(
            provider.GetServices<GamePreview>().Single(card => card.GameId == DragonsDogma2Game.GameId),
            provider.GetService<GamePreviewDiscovery>() is { AllowSystemLookup: false }
                ? static () => []
                : provider.GetRequiredService<PreviewSteamRoots>().Invoke,
            provider.GetRequiredService<ArchiveCheckDiagnostics>()));
    }
}
