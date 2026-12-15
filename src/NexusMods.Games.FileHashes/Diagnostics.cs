using JetBrains.Annotations;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Generators.Diagnostics;
using NexusMods.Paths;

namespace NexusMods.Games.FileHashes;

public partial class Diagnostics
{
    private const string Source = "NexusMods.Games.FileHashes";

    [DiagnosticTemplate] 
    [UsedImplicitly] 
    internal static IDiagnosticTemplate GameFilesDoNotHaveSource = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 1))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxFileHashesGameFilesDoNotHaveSourceTitle)
        .WithSeverity(DiagnosticSeverity.Suggestion)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxFileHashesGameFilesDoNotHaveSourceSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxFileHashesGameFilesDoNotHaveSourceDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<Size>("Size")
            .AddValue<int>("FileCount")
        )
        .Finish();
    
    [DiagnosticTemplate] 
    [UsedImplicitly] 
    internal static IDiagnosticTemplate UndeployableLoadoutDueToMissingGameFiles = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 1))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxFileHashesUndeployableLoadoutDueToMissingGameFilesTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxFileHashesUndeployableLoadoutDueToMissingGameFilesSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxFileHashesUndeployableLoadoutDueToMissingGameFilesDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<Size>("Size")
            .AddValue<int>("FileCount")
            .AddValue<string>("Files")
            .AddValue<string>("Game")
            .AddValue<string>("Store")
            .AddValue<string>("Version")
        )
        .Finish();
}
