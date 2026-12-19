using System.Collections.Frozen;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Networking.NexusWebApi.UpdateFilters;
using NexusMods.Networking.NexusWebApi.V1Interop;
using NexusMods.Sdk;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Networking.NexusWebApi;

/// <summary>
/// Helps with registration of services for Microsoft DI container.
/// </summary>
public static class Services
{
    /// <summary>
    /// Adds the Nexus Web API to your DI Container's service collection.
    /// </summary>
    public static IServiceCollection AddNexusWebApi(this IServiceCollection collection, bool? apiKeyAuth = null)
    {
        collection.AddLoginVerbs();

        // Developer fixtures may explicitly request their own isolated environment key.
        // A normal desktop installation uses its own encrypted store or an in-memory session.
        collection.AddSingleton<NexusServiceClient>();
        collection.AddSingleton<NexusDownloadQueue>();
        collection.AddSingleton<IAccountStore>(s =>
        {
            var directory = AccountStorage.DirectoryFor(s.GetRequiredService<NexusMods.Paths.IFileSystem>());
            return OperatingSystem.IsLinux()
                ? new SecretServiceAccountStore(directory)
                : new WindowsAccountStore(directory);
        });
        collection.AddSingleton<OAuth>(s => new OAuth(s.GetRequiredService<NexusMods.Sdk.Jobs.IJobMonitor>(),
            s.GetRequiredService<ILogger<OAuth>>(), s.GetRequiredService<NexusServiceClient>(),
            s.GetRequiredService<IIDGenerator>(), s.GetRequiredService<IOSInterop>(),
            AccountStorage.DirectoryFor(s.GetRequiredService<NexusMods.Paths.IFileSystem>())));
        collection.AddSingleton(s => new NexusSession(s.GetRequiredService<IAccountStore>(),
            s.GetRequiredService<NexusServiceClient>(), s.GetRequiredService<OAuth>(),
            s.GetRequiredService<TimeProvider>(), apiKeyAuth == true));
        collection.AddSingleton<IHttpMessageFactory>(s => s.GetRequiredService<NexusSession>());
        collection.AddSingleton<IAuthenticatingMessageFactory>(s => s.GetRequiredService<NexusSession>());
        collection.AddSingleton<IIDGenerator, IDGenerator>();

        collection.AddJWTTokenModel();
        collection.AddApiKeyModel();
        collection.AddSingleton(TimeProvider.System);
        collection.AddIgnoreFileUpdateModel();

        collection.AddGameDomainToGameIdMappingModel();
        collection.AddSingleton<GameDomainToGameIdMappingCache>();
        collection.AddSingleton<IGameDomainToGameIdMappingCache>(serviceProvider =>
        {
            var logger = serviceProvider.GetRequiredService<ILogger<LocalMappingCache>>();

            var didParse = LocalMappingCache.TryParseJsonFile(logger, out var gameIdToDomain, out var gameDomainToId);
            Debug.Assert(didParse);

            if (!didParse) logger.LogWarning("Failed to parse local mapping cache data, all mapping requests will be handled by the fallback cache");
            else
            {
                Debug.Assert(gameIdToDomain is not null && gameDomainToId is not null);
                logger.LogInformation("Loaded local mapping cache data with {Count} entries", gameDomainToId?.Count ?? 0);
            }

            var fallbackCache = serviceProvider.GetRequiredService<GameDomainToGameIdMappingCache>();
            return new LocalMappingCache(logger, gameIdToDomain ?? FrozenDictionary<NexusModsGameId, GameDomain>.Empty, gameDomainToId ?? FrozenDictionary<GameDomain, NexusModsGameId>.Empty, fallbackCache);
        });

        collection
            .AddNexusModsLibraryModels()
            .AddSingleton<IGraphQlClient, GraphQlClient>()
            .AddSingleton<NexusModsLibrary>()
            .AddAllSingleton<ILoginManager, LoginManager>()
            .AddSingleton(s => new NexusApiClient(s.GetRequiredService<ILogger<NexusApiClient>>(),
                s.GetRequiredService<IHttpMessageFactory>(), s.GetRequiredService<NexusServiceClient>(),
                s.GetRequiredService<IGraphQlClient>()))
            .AddSingleton<INexusApiClient>(s => s.GetRequiredService<NexusApiClient>())
            .AddSingleton<IVersionNotesSource>(s => s.GetRequiredService<NexusApiClient>())
            .AddSingleton<IModUpdateFilterService, ModUpdateFilterService>()
            .AddAllSingleton<IModUpdateService, ModUpdateService>()
            // NXM registration is opt-in in account settings or via the CLI.
            .AddNexusApiVerbs();

        collection
            .AddNexusGraphQLClient()
            .ConfigureHttpClient((serviceProvider, httpClient) =>
            {
                httpClient.BaseAddress = ClientConfig.GraphQlEndpoint;
                httpClient.DefaultRequestHeaders.UserAgent.Add(ApplicationConstants.UserAgent);

                httpClient.DefaultRequestHeaders.Add(BaseHttpMessageFactory.HeaderApplicationName, ApplicationConstants.UserAgent.ApplicationName);
                httpClient.DefaultRequestHeaders.Add(BaseHttpMessageFactory.HeaderApplicationVersion, ApplicationConstants.UserAgent.ApplicationVersion);

            }, builder => builder
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
                .AddHttpMessageHandler(s => new GraphSessionHandler(s.GetRequiredService<NexusSession>())));

        return collection;
    }

    // The generated GraphQL client is long-lived. Decide at request time so signing
    // out, switching accounts and rotating an OAuth token take effect immediately.
    private sealed class GraphSessionHandler(NexusSession session) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            NexusServiceClient.RequireOfficial(request.RequestUri!);
            request.Headers.Authorization = await session.BrowserHeader(token).ConfigureAwait(false);
            return await base.SendAsync(request, token).ConfigureAwait(false);
        }
    }
}
