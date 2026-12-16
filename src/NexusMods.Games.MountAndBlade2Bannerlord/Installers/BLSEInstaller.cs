using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Games.MountAndBlade2Bannerlord.Installers;

/// <summary>
/// An installer for the 'Bannerlord Software Extender' (BLSE):<br/>
/// - https://www.nexusmods.com/mountandblade2bannerlord/mods/1?tab=description
/// <br/><br/>
/// BLSE ships in approximately this folder structure:
///
/// <code>
/// 📁 bin
///     📁 Gaming.Desktop.x64_Shipping_Client
///         📄 Bannerlord.BLSE.Launcher.exe (139.3 kB)
///         📄 Bannerlord.BLSE.LauncherEx.exe (375.8 kB)
///         📄 Bannerlord.BLSE.Shared.dll (2.7 MB)
///         📄 Bannerlord.BLSE.Standalone.exe (139.3 kB)
///     📁 Win64_Shipping_Client
///         📄 Bannerlord.BLSE.Launcher.exe (139.3 kB)
///         📄 Bannerlord.BLSE.Launcher.exe.config (156 B)
///         📄 Bannerlord.BLSE.LauncherEx.exe (375.8 kB)
///         📄 Bannerlord.BLSE.LauncherEx.exe.config (156 B)
///         📄 Bannerlord.BLSE.Shared.dll (2.7 MB)
///         📄 Bannerlord.BLSE.Standalone.exe (139.3 kB)
///         📄 Bannerlord.BLSE.Standalone.exe.config (156 B)
/// </code>
///
/// This installer will extract the files in the `bin` folder from either `Win64_Shipping_Client` or `Gaming.Desktop.x64_Shipping_Client`
/// based on the user's game store.
/// </summary>
// ReSharper disable once InconsistentNaming
public class BLSEInstaller : ALibraryArchiveInstaller
{
    /// <summary/>
    public BLSEInstaller(IServiceProvider serviceProvider) : base(serviceProvider, serviceProvider.GetRequiredService<ILogger<BLSEInstaller>>()) { }

    /// <inheritdoc/>
    public override ValueTask<InstallerResult> ExecuteAsync(
        LibraryArchive.ReadOnly libraryArchive, LoadoutItemGroup.New loadoutGroup, ITransaction transaction, Loadout.ReadOnly loadout, CancellationToken cancellationToken)
    {
        RelativePath installDir = loadout.Installation.Store == GameStore.XboxGamePass
            ? "bin/Gaming.Desktop.x64_Shipping_Client" : "bin/Win64_Shipping_Client";
        var candidates = libraryArchive.Children
            .Where(file => file.Path.FileName == LoadoutExtensions.BlseExecutable && file.Path.Parent.FileName == installDir.FileName)
            .Select(file => file.Path.Parent)
            .Distinct().ToArray();
        if (candidates.Length == 0)
            return ValueTask.FromResult<InstallerResult>(new NotSupported("No matching BLSE standalone executable"));
        if (candidates.Length != 1)
            throw new InvalidDataException(string.Format(UiText.DuplicateModule, "BLSE"));
        var source = candidates[0];

        // This is the group which contains the files for BLSE.
        var modGroup = new LoadoutItemGroup.New(transaction, out var modGroupEntityId)
        {
            IsGroup = true,
            LoadoutItem = new LoadoutItem.New(transaction, modGroupEntityId)
            {
                Name = "Bannerlord Software Extender (BLSE)",
                LoadoutId = loadout,
                ParentId = loadoutGroup,
            },
        };
        
        foreach (var fileEntry in libraryArchive.Children.Where(file => file.Path.InFolder(source)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = new LoadoutFile.New(transaction, out var entityId)
            {
                Hash = fileEntry.AsLibraryFile().Hash,
                Size = fileEntry.AsLibraryFile().Size,
                LoadoutItemWithTargetPath = new LoadoutItemWithTargetPath.New(transaction, entityId)
                {
                    TargetPath = (loadout.Id, LocationId.Game, installDir.Join(fileEntry.Path.RelativeTo(source))),
                    LoadoutItem = new LoadoutItem.New(transaction, entityId)
                    {
                        Name = fileEntry.AsLibraryFile().FileName,
                        LoadoutId = loadout,
                        ParentId = modGroup,
                    },
                },
            };
        }
        
        return ValueTask.FromResult((InstallerResult)(new Success()));
    }
}
