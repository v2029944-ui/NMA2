using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Games.Generic.Installers;

/// <summary>Installs a single, unwrapped mod file in the game's dedicated directory.</summary>
public sealed class SingleGameFileInstaller(IServiceProvider services, GamePath folder, params Extension[] extensions)
    : ALibraryFileInstaller(services, services.GetRequiredService<ILogger<SingleGameFileInstaller>>()), IStandaloneFileInstaller
{
    public IReadOnlyList<Extension> Extensions => extensions;

    public override bool IsSupportedLibraryFile(LibraryFile.ReadOnly file) =>
        file.FileName == file.FileName.FileName && extensions.Contains(file.FileName.Extension);

    public override ValueTask<InstallerResult> ExecuteAsync(LibraryFile.ReadOnly libraryFile, LoadoutItemGroup.New loadoutGroup,
        ITransaction transaction, Loadout.ReadOnly loadout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSupportedLibraryFile(libraryFile))
            return ValueTask.FromResult<InstallerResult>(new NotSupported("Unsupported game file"));

        _ = new LoadoutFile.New(transaction, out var id)
        {
            Hash = libraryFile.Hash,
            Size = libraryFile.Size,
            LoadoutItemWithTargetPath = new LoadoutItemWithTargetPath.New(transaction, id)
            {
                TargetPath = (loadout.Id, folder.LocationId, folder.Path.Join(libraryFile.FileName)),
                LoadoutItem = new LoadoutItem.New(transaction, id)
                {
                    Name = libraryFile.FileName,
                    LoadoutId = loadout,
                    ParentId = loadoutGroup,
                },
            },
        };
        return ValueTask.FromResult<InstallerResult>(new Success());
    }
}
