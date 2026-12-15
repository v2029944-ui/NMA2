using JetBrains.Annotations;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Abstractions.Diagnostics.References;
using NexusMods.Abstractions.Diagnostics.Values;
using NexusMods.Generators.Diagnostics;

namespace NexusMods.Games.StardewValley;

internal static partial class Diagnostics
{
    private const string Source = "NexusMods.Games.StardewValley";

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate MissingRequiredDependencyTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 1))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyMissingRequiredDependencyTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyMissingRequiredDependencyTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyMissingRequiredDependencyTemplateDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("SMAPIMod")
            .AddValue<string>("MissingDependencyModName")
            .AddValue<string>("MissingDependencyModId")
            .AddValue<NamedLink>("NexusModsDependencyUri")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate RequiredDependencyIsOutdatedTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 2))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyRequiredDependencyIsOutdatedTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyRequiredDependencyIsOutdatedTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyRequiredDependencyIsOutdatedTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("Dependent")
            .AddDataReference<LoadoutItemGroupReference>("Dependency")
            .AddValue<string>("MinimumVersion")
            .AddValue<string>("CurrentVersion")
            .AddValue<NamedLink>("NexusModsDependencyUri")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate SMAPIRequiredButNotInstalledTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 3))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySMAPIRequiredButNotInstalledTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySMAPIRequiredButNotInstalledTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySMAPIRequiredButNotInstalledTemplateDetails
    )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<int>("ModCount")
            .AddValue<NamedLink>("NexusModsSMAPIUri")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate SMAPIRequiredButDisabledTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 4))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySMAPIRequiredButDisabledTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySMAPIRequiredButDisabledTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySMAPIRequiredButDisabledTemplateDetails
    )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<int>("ModCount")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate DisabledRequiredDependencyTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 5))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyDisabledRequiredDependencyTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyDisabledRequiredDependencyTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyDisabledRequiredDependencyTemplateDetails
    )
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("SMAPIMod")
            .AddDataReference<LoadoutItemGroupReference>("Dependency")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate ModCompatabilityObsoleteTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 6))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyModCompatabilityObsoleteTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyModCompatabilityObsoleteTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyModCompatabilityObsoleteTemplateDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("SMAPIMod")
            .AddValue<string>("SMAPIModName")
            .AddValue<string>("ReasonPhrase")
            .AddValue<NamedLink>("SMAPIModList")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate ModCompatabilityAssumeBrokenTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 7))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyModCompatabilityAssumeBrokenTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyModCompatabilityAssumeBrokenTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyModCompatabilityAssumeBrokenTemplateDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("SMAPIMod")
            .AddValue<string>("SMAPIModName")
            .AddValue<string>("ReasonPhrase")
            .AddValue<NamedLink>("ModLink")
            .AddValue<string>("ModVersion")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate GameVersionOlderThanMinimumGameVersionTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 8))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyGameVersionOlderThanMinimumGameVersionTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyGameVersionOlderThanMinimumGameVersionTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyGameVersionOlderThanMinimumGameVersionTemplateDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("SMAPI")
            .AddValue<string>("SMAPIVersion")
            .AddValue<string>("MinimumGameVersion")
            .AddValue<string>("CurrentGameVersion")
            .AddValue<string>("NewestSupportedSMAPIVersionForCurrentGameVersion")
            .AddValue<NamedLink>("SMAPINexusModsLink")
            .AddValue<NamedLink>("GitHubData")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate GameVersionNewerThanMaximumGameVersionTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 9))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyGameVersionNewerThanMaximumGameVersionTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyGameVersionNewerThanMaximumGameVersionTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyGameVersionNewerThanMaximumGameVersionTemplateDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("SMAPI")
            .AddValue<string>("SMAPIVersion")
            .AddValue<string>("MaximumGameVersion")
            .AddValue<string>("CurrentGameVersion")
            .AddValue<string>("NewestSupportedSMAPIVersionForCurrentGameVersion")
            .AddValue<NamedLink>("SMAPINexusModsLink")
            .AddValue<NamedLink>("GitHubData")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate SuggestSMAPIVersionTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 10))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySuggestSMAPIVersionTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Suggestion)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySuggestSMAPIVersionTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySuggestSMAPIVersionTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("LatestSMAPIVersion")
            .AddValue<string>("CurrentGameVersion")
            .AddValue<NamedLink>("SMAPINexusModsLink")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate SMAPIVersionOlderThanMinimumAPIVersion = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 11))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySMAPIVersionOlderThanMinimumAPIVersionTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySMAPIVersionOlderThanMinimumAPIVersionSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleySMAPIVersionOlderThanMinimumAPIVersionDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("SMAPIMod")
            .AddValue<string>("SMAPIModName")
            .AddValue<string>("MinimumAPIVersion")
            .AddValue<string>("CurrentSMAPIVersion")
            .AddValue<NamedLink>("NexusModsLink")
            .AddValue<NamedLink>("SMAPINexusModsLink")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate GameVersionOlderThanModMinimumGameVersionTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 12))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyGameVersionOlderThanModMinimumGameVersionTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyGameVersionOlderThanModMinimumGameVersionTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyGameVersionOlderThanModMinimumGameVersionTemplateDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("SMAPIMod")
            .AddValue<string>("SMAPIModName")
            .AddValue<string>("MinimumGameVersion")
            .AddValue<string>("CurrentGameVersion")
            .AddValue<NamedLink>("NexusModsLink")
        )
        .Finish();

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate ModOverwritesGameFilesTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 13))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyModOverwritesGameFilesTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyModOverwritesGameFilesTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxStardewValleyModOverwritesGameFilesTemplateDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddDataReference<LoadoutItemGroupReference>("Group")
            .AddValue<string>("GroupName")
            .AddValue<NamedLink>("SMAPIWikiLink")
            .AddValue<NamedLink>("SMAPIWikiTableLink")
        )
        .Finish();
}
