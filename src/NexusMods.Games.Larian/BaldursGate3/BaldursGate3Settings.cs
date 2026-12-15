using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Settings;

namespace NexusMods.Games.Larian.BaldursGate3;

public class BaldursGate3Settings : ISettings
{
    /// <summary>
    /// If true, the contents of the game folder will be backed up. If the game updates
    /// the loadout may become invalid. If mods are installed into this folder via the app they
    /// will still be backed up as needed
    /// </summary>
    public bool DoFullGameBackup { get; set; } = false;
    
    public static ISettingsBuilder Configure(ISettingsBuilder settingsBuilder)
    {
        return settingsBuilder.ConfigureProperty(
            x => x.DoFullGameBackup,
            new PropertyOptions<BaldursGate3Settings, bool>
            {
                Section = Sections.Experimental,
                DisplayNameFactory = static () => UiText.BackupBG3,
                DescriptionFactory = _ => UiText.BackupHelp,
            },
            new BooleanContainerOptions()
        );
    }
}
