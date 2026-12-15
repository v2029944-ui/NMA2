using NexusMods.Sdk.Localization;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Paths;
using NexusMods.Sdk.FileExtractor;
using NexusMods.Sdk.ProxyConsole;

namespace NexusMods.Backend.FileExtractor;

/// <summary>
/// Extracts files from an archive.
/// </summary>
public static class Verbs
{
    public static IServiceCollection AddFileExtractorVerbs(this IServiceCollection services) =>
        services.AddVerb(() => ExtractArchive);

    [Verb("extract-archive", nameof(UiText.CliVerbExtractArchive))]
    private static async Task<int> ExtractArchive([Option("i", "inputFile", nameof(UiText.CliOptionInputArchive))] AbsolutePath inputFile,
        [Option("o", "outputFolder", nameof(UiText.CliOptionExtractPath))] AbsolutePath outputFolder,
        [Injected] IFileExtractor extractor,
        [Injected] CancellationToken token)
    {
        await extractor.ExtractAllAsync(inputFile, outputFolder, token);
        return 0;
    }

}
