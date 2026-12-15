using NexusMods.Sdk.Localization;
using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Cli;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.ProxyConsole;

namespace NexusMods.DataModel.CommandLine.Verbs;

/// <summary>
/// Routines for importing and exporting the data model
/// </summary>
public static class GeneralVerbs
{
    /// <summary>
    /// Register the import/export verbs
    /// </summary>
    /// <param name="services"></param>
    /// <returns></returns>
    public static IServiceCollection AddImportExportVerbs(this IServiceCollection services) =>
        services.AddVerb(() => Export)
            .AddVerb(() => Ui)
            .AddModule("datamodel", UiText.CliModuleDatamodel);
    
    [Verb("datamodel export", nameof(UiText.CliVerbDatamodelExport))]
    private static async Task<int> Export([Injected] IRenderer renderer, 
        [Injected] IConnection connection,
        [Option("o", "output", nameof(UiText.CliOptionExportFile))] AbsolutePath output)
    {
        await using var stream = output.Create();
        await renderer.RenderAsync(Renderable.Text("Exporting data model to file"));
        await using var deflateStream = new DeflateStream(stream, CompressionLevel.Optimal); 
        await connection.DatomStore.ExportAsync(deflateStream);
        await renderer.RenderAsync(Renderable.Text("Exported data model to file"));
        return 0;
    }

    [Verb("datamodel ui", nameof(UiText.CliVerbDatamodelUi))]
    private static async Task<int> Ui(
        [Injected] IRenderer renderer,
        [Injected] IConnection connection)
    {
        try
        {
            connection.DuckDBQueryEngine.ExecuteNoPepare("INSTALL ui; LOAD ui; CALL start_ui();");
        }
        catch (Exception e)
        {
            await renderer.RenderAsync(Renderable.Text($"Error starting UI: {e.Message}"));
            return 1;
        }
        return 0;
    }

}
