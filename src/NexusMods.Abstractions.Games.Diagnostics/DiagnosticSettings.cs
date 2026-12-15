using NexusMods.Sdk.Localization;
using JetBrains.Annotations;
using NexusMods.Sdk.Settings;

namespace NexusMods.Abstractions.Diagnostics;

/// <summary>
/// Settings to configure the <see cref="IDiagnosticManager"/>.
/// </summary>
[PublicAPI]
public class DiagnosticSettings : ISettings
{
    /// <summary>
    /// Gets the minimum severity. Diagnostics with a lower severity will be discarded.
    /// </summary>
    public DiagnosticSeverity MinimumSeverity { get; init; } = DiagnosticSeverity.Suggestion;

    /// <inheritdoc/>
    public static ISettingsBuilder Configure(ISettingsBuilder settingsBuilder)
    {
        return settingsBuilder.ConfigureProperty(
            x => x.MinimumSeverity,
            new PropertyOptions<DiagnosticSettings, DiagnosticSeverity>
            {
                Section = Sections.General,
                DisplayNameFactory = static () => UiText.Severity,
                DescriptionFactory = _ => UiText.SeverityHelp,
            },
            SingleValueMultipleChoiceContainerOptions.Create<DiagnosticSeverity>(
                valueComparer: EqualityComparer<DiagnosticSeverity>.Default,
                allowedValues: [
                    DiagnosticSeverity.Suggestion,
                    DiagnosticSeverity.Warning,
                    DiagnosticSeverity.Critical,
                ],
                valueToDisplayString: static severity => severity switch
                {
                    // TODO: translate
                    DiagnosticSeverity.Suggestion => UiText.Suggestion,
                    DiagnosticSeverity.Warning => UiText.Warning,
                    DiagnosticSeverity.Critical => UiText.Critical,
                    _ => string.Format(UiText.Unknown, severity),
                }
            )
        );
    }
}
