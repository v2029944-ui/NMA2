using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Sdk.Settings;
using NexusMods.Games.Larian.BaldursGate3.Emitters;
using NexusMods.Games.Larian.BaldursGate3.RunGameTools;

namespace NexusMods.Games.Larian.BaldursGate3;

public static class Services
{
    public static IServiceCollection AddBaldursGate3(this IServiceCollection services)
    {
        services
            .AddGameIntegration<BaldursGate3>()
            .AddSingleton<IModManifestReader, PakManifestReader>()
            .AddSingleton<ITool, BG3RunGameTool>()
            .AddSettings<BaldursGate3Settings>()
            .AddPipelines()
            // diagnostics
            .AddSingleton<DependencyDiagnosticEmitter>();

        return services;
    }
}
