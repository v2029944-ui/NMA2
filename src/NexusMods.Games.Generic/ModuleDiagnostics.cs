using JetBrains.Annotations;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Generators.Diagnostics;

namespace NexusMods.Games.Generic;

public static partial class ModuleDiagnostics
{
    public static Diagnostic Invalid(string reason) => CreateInvalidOrder(reason);

    [DiagnosticTemplate]
    [UsedImplicitly]
    internal static IDiagnosticTemplate InvalidOrder = DiagnosticTemplateBuilder.Start()
        .WithId(new DiagnosticId("NexusMods.Games.Generic.ModuleOrder", number: 1))
        .WithTitle(global::NexusMods.Sdk.Localization.UiText.DxModuleOrderTitle)
        .WithSeverity(DiagnosticSeverity.Critical)
        .WithSummary(global::NexusMods.Sdk.Localization.UiText.DxModuleOrderSummary)
        .WithDetails(global::NexusMods.Sdk.Localization.UiText.DxModuleOrderDetails)
        .WithMessageData(builder => builder.AddValue<string>("Reason"))
        .Finish();
}
