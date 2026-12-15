using NexusMods.Sdk.Localization;
using JetBrains.Annotations;
using NexusMods.Sdk;
using NexusMods.Sdk.Settings;

namespace NexusMods.Backend.Games.Locators;

public record GameLocatorSettings : ISettings
{
    public bool EnableXboxGamePass { get; [UsedImplicitly] set; } = ApplicationConstants.IsDebug;

    public static ISettingsBuilder Configure(ISettingsBuilder settingsBuilder)
    {
        return settingsBuilder
            .ConfigureBackend(StorageBackendOptions.Use(StorageBackends.Json))
            .ConfigureProperty(
                x => x.EnableXboxGamePass,
                new PropertyOptions<GameLocatorSettings, bool>
                {
                    Section = Sections.Experimental,
                    DisplayNameFactory = static () => UiText.SupportXbox,
                    DescriptionFactory = _ => UiText.SupportXboxHelp,
                    RequiresRestart = true,
                },
                new BooleanContainerOptions()
            );
    }
}
