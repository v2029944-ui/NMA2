using NexusMods.Sdk.Localization;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Cli;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.ProxyConsole;

namespace NexusMods.DataModel.CommandLine.Verbs;

internal static class ToolVerbs
{
    internal static IServiceCollection AddToolVerbs(this IServiceCollection collection) =>
        collection.AddVerb(() => ListTools)
            .AddVerb(() => RunTool);

    [Verb("list-tools", nameof(UiText.CliVerbListTools))]
    private static async Task<int> ListTools([Injected] IRenderer renderer,
        [Injected] IEnumerable<ITool> tools,
        [Injected] CancellationToken token)
    {
        await renderer.Table(new[] { "Name", "Description" },
            tools.Select(t => new object[] { t.Name, string.Join(", ", t.GameIds) }));
        return 0;
    }

    [Verb("run-tool", nameof(UiText.CliVerbRunTool))]
    private static async Task<int> RunTool([Injected] IRenderer renderer,
        [Option("t", "tool", nameof(UiText.CliOptionTool))] ITool tool,
        [Option("l", "loadout", nameof(UiText.CliOptionToolProfile))] LoadoutId loadout,
        [Injected] IToolManager toolManager,
        [Injected] CancellationToken token)
    {
        throw new NotImplementedException();
        /*
        await renderer.WithProgress(token, async () =>
        {
            await toolManager.RunTool(tool, loadout.Value, token:token);
            return 0;
        });
        return 0;
        */
    }
}
