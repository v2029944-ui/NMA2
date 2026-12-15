using NexusMods.Sdk.Localization;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Cli;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Sdk.NexusModsApi;
using NexusMods.Sdk.ProxyConsole;

namespace NexusMods.Networking.NexusWebApi;

internal static class NexusApiVerbs
{
    internal static IServiceCollection AddNexusApiVerbs(this IServiceCollection collection) =>
        collection
            .AddModule("nexus", UiText.CliModuleNexus)
            .AddVerb(() => NexusApiVerify)
            .AddVerb(() => NexusDownloadLinks);


    [Verb("nexus verify", nameof(UiText.CliVerbNexusVerify))]
    private static async Task<int> NexusApiVerify([Injected] IRenderer renderer,
        [Injected] NexusApiClient nexusApiClient,
        [Injected] IAuthenticatingMessageFactory messageFactory,
        [Injected] CancellationToken token)
    {
        var userInfo = await messageFactory.Verify(nexusApiClient, token);
        
        await renderer.Table(["Name", "Premium"],
        [
            [
                userInfo?.Name ?? "<Not logged in>",
                    userInfo?.UserRole == UserRole.Premium,
            ],
        ]);

        return 0;
    }

    [Verb("nexus download-links", nameof(UiText.CliVerbNexusDownloadLinks))]
    private static async Task<int> NexusDownloadLinks([Injected] IRenderer renderer,
        [Option("g", "gameDomain", nameof(UiText.CliOptionGameDomain))] string gameDomain,
        [Option("m", "modId", nameof(UiText.CliOptionModId))] ModId modId,
        [Option("f", "fileId", nameof(UiText.CliOptionFileId))] FileId fileId,
        [Injected] NexusApiClient nexusApiClient,
        [Injected] CancellationToken token)
    {
        var links = await nexusApiClient.DownloadLinksAsync(gameDomain, modId, fileId, token);

        await renderer.Table(["Source", "Link"],
            links.Data.Select(x => new object[] { x.ShortName, x.Uri }));
        return 0;
    }
}
