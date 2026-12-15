using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Settings;

namespace NexusMods.Games.StardewValley;

public class StardewValleySettings : ISettings
{
    /// <summary>
    /// If true, the contents of the Content folder will not be backed up. If the game updates
    /// the loadout may become invalid. If mods are installed into this folder via the app they
    /// will still be backed up as needed
    /// </summary>
    public bool DoFullGameBackup { get; set; } = false;

    /// <summary>Allow optional lookups of mod metadata on smapi.io.</summary>
    public bool AllowSmapiLookups { get; set; }

    public static ISettingsBuilder Configure(ISettingsBuilder settingsBuilder)
    {
        return settingsBuilder.ConfigureProperty(
            x => x.DoFullGameBackup,
            new PropertyOptions<StardewValleySettings, bool>
            {
                Section = Sections.Experimental,
                DisplayNameFactory = static () => UiText.BackupStardew,
                DescriptionFactory = _ => UiText.BackupHelp,
            },
            new BooleanContainerOptions()
        ).ConfigureProperty(
            x => x.AllowSmapiLookups,
            new PropertyOptions<StardewValleySettings, bool>
            {
                Section = Sections.Privacy,
                DisplayNameFactory = static () => UiText.SmapiLookup,
                DescriptionFactory = _ => UiText.SmapiLookupInfo,
            },
            new BooleanContainerOptions()
        );
    }
}
