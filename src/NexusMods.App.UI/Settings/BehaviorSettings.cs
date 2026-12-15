using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Settings;

namespace NexusMods.App.UI.Settings;

public record BehaviorSettings : ISettings
{
    public bool BringWindowToFront { get; set; } = true;

    public static ISettingsBuilder Configure(ISettingsBuilder settingsBuilder)
    {
        return settingsBuilder.ConfigureProperty(
            x => x.BringWindowToFront,
            new PropertyOptions<BehaviorSettings, bool>
            {
                Section = Sections.General,
                DisplayNameFactory = static () => UiText.Foreground,
                DescriptionFactory = _ => UiText.ForegroundHelp,
            },
            new BooleanContainerOptions()
        );
    }
}
