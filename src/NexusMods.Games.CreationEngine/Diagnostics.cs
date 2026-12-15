using JetBrains.Annotations;
using Mutagen.Bethesda.Plugins;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Abstractions.Diagnostics.References;
using NexusMods.Abstractions.Diagnostics.Values;
using NexusMods.Generators.Diagnostics;

namespace NexusMods.Games.CreationEngine;

internal static partial class Diagnostics
{
    private const string Source = "NexusMods.Games.CreationEngine";

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate MissingMaster = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 1))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxCreationEngineMissingMasterTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxCreationEngineMissingMasterSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxCreationEngineMissingMasterDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("Mod")
            .AddValue<ModKey>("PluginName")
            .AddValue<ModKey>("MissingMasterPluginName")
        )
        .Finish();

    
    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate MissingMasterIsDisabled = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 2))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxCreationEngineMissingMasterIsDisabledTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxCreationEngineMissingMasterIsDisabledSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxCreationEngineMissingMasterIsDisabledDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("Mod")
            .AddValue<ModKey>("PluginName")
            .AddValue<ModKey>("MissingMasterPluginName")
            .AddValue<LoadoutItemGroupReference>("MissingMasterMod")
        )
        .Finish();

  
}
