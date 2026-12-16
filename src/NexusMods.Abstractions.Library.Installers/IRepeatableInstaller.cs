using NexusMods.Abstractions.Loadouts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Abstractions.Library.Installers;

/// <summary>Reuses the choices from this installation only, if still applicable.</summary>
public interface IRepeatableInstaller : ILibraryItemInstaller
{
    ValueTask<InstallerResult> RepeatAsync(LibraryItem.ReadOnly item, LoadoutItemGroup.New group,
        ITransaction transaction, Loadout.ReadOnly loadout, string choices, CancellationToken token);
}
