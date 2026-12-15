using JetBrains.Annotations;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Abstractions.Diagnostics.References;
using NexusMods.Abstractions.Diagnostics.Values;
using NexusMods.Generators.Diagnostics;


namespace NexusMods.Games.Larian.BaldursGate3;

internal static partial class Diagnostics
{
    private const string Source = "NexusMods.Games.Larian.BaldursGate3";

    [DiagnosticTemplate] [UsedImplicitly] internal static IDiagnosticTemplate MissingDependencyTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 1))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxLarianMissingDependencyTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxLarianMissingDependencyTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxLarianMissingDependencyTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("ModName")
            .AddValue<string>("MissingDepName")
            .AddValue<string>("MissingDepVersion")
            .AddValue<string>("PakModuleName")
            .AddValue<string>("PakModuleVersion")
            .AddValue<NamedLink>("NexusModsLink")
        )
        .Finish();

    [DiagnosticTemplate] [UsedImplicitly] internal static IDiagnosticTemplate OutdatedDependencyTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 2))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxLarianOutdatedDependencyTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxLarianOutdatedDependencyTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxLarianOutdatedDependencyTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("ModName")
            .AddValue<string>("PakModuleName")
            .AddValue<string>("PakModuleVersion")
            .AddDataReference<LoadoutItemGroupReference>("DepModName")
            .AddValue<string>("DepName")
            .AddValue<string>("MinDepVersion")
            .AddValue<string>("CurrentDepVersion")
        )
        .Finish();


    [DiagnosticTemplate] [UsedImplicitly] internal static IDiagnosticTemplate InvalidPakFileTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 3))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxLarianInvalidPakFileTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxLarianInvalidPakFileTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxLarianInvalidPakFileTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("ModName")
            .AddValue<string>("PakFileName")
        )
        .Finish();

    [DiagnosticTemplate] [UsedImplicitly] internal static IDiagnosticTemplate MissingRequiredScriptExtenderTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 4))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxLarianMissingRequiredScriptExtenderTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxLarianMissingRequiredScriptExtenderTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxLarianMissingRequiredScriptExtenderTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("ModName")
            .AddValue<string>("PakName")
            .AddValue<NamedLink>("BG3SENexusLink")
        )
        .Finish();
    
    [DiagnosticTemplate] [UsedImplicitly] internal static IDiagnosticTemplate Bg3SeWineDllOverrideSteamTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 5))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxLarianBg3SeWineDllOverrideSteamTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Suggestion)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxLarianBg3SeWineDllOverrideSteamTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxLarianBg3SeWineDllOverrideSteamTemplateDetails
        
        )
        .WithMessageData(messageBuilder => messageBuilder.AddValue<string>("Template"))
        .Finish();
}
