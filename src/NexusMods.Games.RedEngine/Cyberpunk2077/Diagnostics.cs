using JetBrains.Annotations;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Abstractions.Diagnostics.References;
using NexusMods.Abstractions.Diagnostics.Values;

using NexusMods.Abstractions.Loadouts;
using NexusMods.Games.RedEngine.Cyberpunk2077.Emitters;
using NexusMods.Generators.Diagnostics;
using NexusMods.Paths;
using NexusMods.Sdk.Games;

namespace NexusMods.Games.RedEngine.Cyberpunk2077;

public static partial class Diagnostics
{
    public const string Source = "NexusMods.Games.RedEngine.Cyberpunk2077";

    [DiagnosticTemplate] 
    [UsedImplicitly] 
    internal static IDiagnosticTemplate MissingModWithKnownNexusUri = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 1))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingModWithKnownNexusUriTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingModWithKnownNexusUriSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingModWithKnownNexusUriDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("Group")
            .AddValue<string>("DependencyName")
            .AddValue<NamedLink>("NexusModsDependencyUri")
            .AddValue<string>("Explanation")
            .AddValue<GamePath>("Path")
            .AddValue<GamePath>("SearchPath")
            .AddValue<Extension>("SearchExtension")
        )
        .Finish();

    
    [DiagnosticTemplate] 
    [UsedImplicitly] 
    internal static IDiagnosticTemplate MissingModWithKnownNexusUriWithStringSegment = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 1))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingModWithKnownNexusUriWithStringSegmentTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingModWithKnownNexusUriWithStringSegmentSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingModWithKnownNexusUriWithStringSegmentDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("Group")
            .AddValue<string>("DependencyName")
            .AddValue<NamedLink>("NexusModsDependencyUri")
            .AddValue<string>("Explanation")
            .AddValue<GamePath>("Path")
            .AddValue<GamePath>("SearchPath")
            .AddValue<Extension>("SearchExtension")
            .AddValue<string>("MatchingSegment")
            .AddValue<int>("LineNumber")
        )
        .Finish();

    [DiagnosticTemplate] 
    [UsedImplicitly] 
    internal static IDiagnosticTemplate DisabledGroupDependency = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 2))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxRedEngineDisabledGroupDependencyTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxRedEngineDisabledGroupDependencySummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxRedEngineDisabledGroupDependencyDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("Group")
            .AddDataReference<LoadoutItemGroupReference>("DependencyGroup")
            .AddValue<string>("DependencyName")
            .AddValue<string>("Explanation")
            .AddValue<GamePath>("Path")
            .AddValue<GamePath>("SearchPath")
            .AddValue<Extension>("SearchExtension")
        )
        .Finish();
    
    [DiagnosticTemplate] 
    [UsedImplicitly] 
    internal static IDiagnosticTemplate DisabledGroupDependencyWithStringSegment = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 2))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxRedEngineDisabledGroupDependencyWithStringSegmentTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxRedEngineDisabledGroupDependencyWithStringSegmentSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxRedEngineDisabledGroupDependencyWithStringSegmentDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("Group")
            .AddDataReference<LoadoutItemGroupReference>("DependencyGroup")
            .AddValue<string>("DependencyName")
            .AddValue<string>("Explanation")
            .AddValue<GamePath>("Path")
            .AddValue<GamePath>("SearchPath")
            .AddValue<Extension>("SearchExtension")
            .AddValue<string>("MatchingSegment")
            .AddValue<int>("LineNumber")
        )
        .Finish();
    
    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate MissingProtontricksForRedMod = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 3))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingProtontricksForRedModTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingProtontricksForRedModSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingProtontricksForRedModDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<NamedLink>("ProtontricksUri")
        )
        .Finish();
    
    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate MissingRedModDependency = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 4))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingRedModDependencyTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingRedModDependencySummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxRedEngineMissingRedModDependencyDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<NamedLink>("RedmodLink")
            .AddValue<NamedLink>("GenericLink")
            .AddValue<int>("ModCount")
            .AddValue<string>("RedModFolder")
            .AddValue<string>("RedModEXE")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate RequiredWineDllOverrides = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 5))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxRedEngineRequiredWineDllOverridesTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxRedEngineRequiredWineDllOverridesSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxRedEngineRequiredWineDllOverridesDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("Instructions")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate RequiredWinetricksPackages = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 6))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxRedEngineRequiredWinetricksPackagesTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxRedEngineRequiredWinetricksPackagesSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxRedEngineRequiredWinetricksPackagesDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("Instructions")
        )
        .Finish();
}
