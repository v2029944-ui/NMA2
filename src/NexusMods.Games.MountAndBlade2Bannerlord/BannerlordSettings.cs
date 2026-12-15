using NexusMods.Sdk.Localization;

using NexusMods.Sdk.Settings;

namespace NexusMods.Games.MountAndBlade2Bannerlord;

public class BannerlordSettings : ISettings
{
    public bool DoFullGameBackup { get; set; } = false;
    public bool BetaSorting { get; set; } = false;


    public static ISettingsBuilder Configure(ISettingsBuilder settingsBuilder)
    {
        return settingsBuilder.ConfigureProperty(
            x => x.DoFullGameBackup,
            new PropertyOptions<BannerlordSettings, bool>
            {
                Section = Sections.Experimental,
                DisplayNameFactory = static () => string.Format(UiText.BackupNamed, Bannerlord.DisplayName),
                DescriptionFactory = _ => UiText.BackupHelp,
            },
            new BooleanContainerOptions()
        );
    }
}
