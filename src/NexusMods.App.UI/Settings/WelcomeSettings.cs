using NexusMods.Sdk.Settings;

namespace NexusMods.App.UI.Settings;

public record WelcomeSettings : ISettings
{
    public bool HasShownWelcomeMessage { get; set; }

    public bool NxmPromptDismissed { get; init; }
    public string? PreviousNxmDesktop { get; init; }

    public static ISettingsBuilder Configure(ISettingsBuilder settingsBuilder) => settingsBuilder;
}
