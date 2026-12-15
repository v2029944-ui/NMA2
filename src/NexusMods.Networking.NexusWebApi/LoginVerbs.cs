using NexusMods.Sdk.Localization;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Sdk.ProxyConsole;

namespace NexusMods.Networking.NexusWebApi;

internal static class LoginVerbs
{
    internal static IServiceCollection AddLoginVerbs(this IServiceCollection collection) =>
        collection.AddVerb(() => NexusLogin)
            .AddVerb(() => NexusLogout)
            .AddVerb(() => SetApiKey);

    [Verb("nexus-login", nameof(UiText.CliVerbNexusLogin))]
    private static async Task<int> NexusLogin([Injected] LoginManager loginManager,
        [Injected] CancellationToken token)
    {
        await loginManager.LoginAsync(token);
        return 0;
    }

    [Verb("nexus-logout", nameof(UiText.CliVerbNexusLogout))]
    private static async Task<int> NexusLogout([Injected] LoginManager loginManager)
    {
        await loginManager.Logout();
        return 0;
    }

    [Verb("nexus-api-key", nameof(UiText.CliVerbNexusApiKey))]
    private static async Task<int> SetApiKey([Injected] ApiKeyMessageFactory apiKeyMessageFactory,
    [Option("a", "apiey", nameof(UiText.CliOptionApiKey))] string key)
    {
        await apiKeyMessageFactory.SetApiKey(key);
        return 0;
    }

}
