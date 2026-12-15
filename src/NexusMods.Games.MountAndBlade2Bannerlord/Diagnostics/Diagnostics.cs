using JetBrains.Annotations;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Abstractions.Diagnostics.Values;
using NexusMods.Generators.Diagnostics;
namespace NexusMods.Games.MountAndBlade2Bannerlord.Diagnostics;

internal static partial class Diagnostics
{
    private const string Source = "NexusMods.Games.MountAndBlade2Bannerlord";

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate MissingDependencyTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 0))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingDependencyTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingDependencyTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingDependencyTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("DependencyId")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate MissingVersionRangeTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 1))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingVersionRangeTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingVersionRangeTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingVersionRangeTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("DependencyId")
            .AddValue<string>("VersionRange")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate ModVersionRangeTooLowTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 2))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModVersionRangeTooLowTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModVersionRangeTooLowTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModVersionRangeTooLowTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("DependencyId")
            .AddValue<string>("VersionRange")
            .AddValue<string>("InstalledVersion")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate ModVersionRangeTooHighTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 3))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModVersionRangeTooHighTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModVersionRangeTooHighTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModVersionRangeTooHighTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("DependencyId")
            .AddValue<string>("VersionRange")
            .AddValue<string>("InstalledVersion")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate MissingDependencyWithVersionTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 4))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingDependencyWithVersionTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingDependencyWithVersionTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingDependencyWithVersionTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("DependencyId")
            .AddValue<string>("Version")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate ModIncompatibleTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 5))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModIncompatibleTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModIncompatibleTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModIncompatibleTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("IncompatibleName")
            .AddValue<string>("IncompatibleId")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate ModVersionTooLowTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 6))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModVersionTooLowTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModVersionTooLowTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModVersionTooLowTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("DependencyId")
            .AddValue<string>("DependencyName")
            .AddValue<string>("Version")
            .AddValue<string>("InstalledVersion")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate BothRequiredAndIncompatibleTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 7))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordBothRequiredAndIncompatibleTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordBothRequiredAndIncompatibleTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordBothRequiredAndIncompatibleTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("ConflictingId")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate LoadOrderConflictTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 8))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordLoadOrderConflictTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordLoadOrderConflictTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordLoadOrderConflictTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("ConflictingId")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate CircularDependencyTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 9))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordCircularDependencyTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordCircularDependencyTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordCircularDependencyTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("CircularDependencyId")
            .AddValue<string>("CircularDependencyName")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate ModMustLoadAfterTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 10))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModMustLoadAfterTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModMustLoadAfterTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModMustLoadAfterTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("DependencyId")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate ModMustLoadBeforeTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 11))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModMustLoadBeforeTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Warning)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModMustLoadBeforeTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModMustLoadBeforeTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("DependencyId")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate ModBadConfigMissingIdTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 12))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigMissingIdTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigMissingIdTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigMissingIdTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModName")
            .AddValue<string>("ModNameNoSpaces")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate ModBadConfigMissingNameTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 13))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigMissingNameTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigMissingNameTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigMissingNameTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate ModBadConfigNullDependencyTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 14))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigNullDependencyTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigNullDependencyTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigNullDependencyTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
        )
        .Finish();

    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate ModBadConfigDependencyMissingIdTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 15))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigDependencyMissingIdTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigDependencyMissingIdTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordModBadConfigDependencyMissingIdTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
        )
        .Finish();
    
    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate MissingProtontricksForRedMod = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, number: 16))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingProtontricksForRedModTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingProtontricksForRedModSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingProtontricksForRedModDetails)
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<NamedLink>("ProtontricksUri")
        )
        .Finish();
    
    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate MissingBLSETemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 16))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingBLSETemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingBLSETemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingBLSETemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<string>("ModId")
            .AddValue<string>("ModName")
            .AddValue<string>("DependencyId")
            .AddValue<NamedLink>("BLSELink")
        )
        .Finish();
    
    [DiagnosticTemplate, UsedImplicitly]
    internal static IDiagnosticTemplate MissingHarmonyTemplate = DiagnosticTemplateBuilder
        .Start()
        .WithId(new DiagnosticId(Source, 17))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingHarmonyTemplateTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingHarmonyTemplateSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxMountAndBlade2BannerlordMissingHarmonyTemplateDetails
        )
        .WithMessageData(messageBuilder => messageBuilder
            .AddValue<NamedLink>("HarmonyLink")
        )
        .Finish();
}
