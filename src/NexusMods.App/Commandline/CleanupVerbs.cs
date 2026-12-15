using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Cli;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.ProxyConsole;

namespace NexusMods.App.Commandline;

internal static class CleanupVerbs
{
    internal static IServiceCollection AddCleanupVerbs(this IServiceCollection services) =>
        services.AddVerb(() => UninstallApp);

    // Custom archive directories may be shared with other applications. The portable
    // build cannot infer ownership from a settings entry. Preserve the old verb for
    // callers, explain the manual steps and never report a successful removal.
    [Verb("uninstall-app", nameof(UiText.CliVerbUninstallApp))]
    private static async Task<int> UninstallApp([Injected] IRenderer renderer)
    {
        await renderer.Text(UiText.CliUninstallHint);
        return 2;
    }
}
