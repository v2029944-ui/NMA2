using Bannerlord.LauncherManager.Models;
using Bannerlord.ModuleManager;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Games.MountAndBlade2Bannerlord.LauncherManager;
using NexusMods.Games.MountAndBlade2Bannerlord.Models;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using static NexusMods.Games.MountAndBlade2Bannerlord.BannerlordConstants;
using GameStore = Bannerlord.LauncherManager.Models.GameStore;

namespace NexusMods.Games.MountAndBlade2Bannerlord.Installers;

public sealed class BannerlordModInstaller : ALibraryArchiveInstaller
{
    private readonly LauncherManagerFactory _launcherManagerFactory;
    private readonly IFileStore _fileStore;

    public BannerlordModInstaller(IServiceProvider serviceProvider) : base(serviceProvider, serviceProvider.GetRequiredService<ILogger<BannerlordModInstaller>>())
    {
        _launcherManagerFactory = serviceProvider.GetRequiredService<LauncherManagerFactory>();
        _fileStore = serviceProvider.GetRequiredService<IFileStore>();
    }

    public override async ValueTask<InstallerResult> ExecuteAsync(LibraryArchive.ReadOnly libraryArchive, LoadoutItemGroup.New loadoutGroup, ITransaction transaction, Loadout.ReadOnly loadout, CancellationToken cancellationToken)
    {
        var moduleInfoFileTuples = await GetModuleInfoFiles(libraryArchive, cancellationToken);
        if (moduleInfoFileTuples.Count == 0) return new NotSupported(Reason: "Found no module info files in the archive");

        var files = libraryArchive.Children.ToDictionary(x => x.Path);
        var launcherManager = _launcherManagerFactory.Get(loadout.Installation);
        var xbox = loadout.Installation.Store == Sdk.Games.GameStore.XboxGamePass;
        var destinations = new Dictionary<RelativePath, RelativePath>();
        foreach (var (moduleInfoFile, moduleInfo) in moduleInfoFileTuples)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parent = moduleInfoFile.Path.Parent;
            
            var moduleInfoWithPath = new ModuleInfoExtendedWithMetadata(moduleInfo, ModuleProviderType.Vortex, moduleInfoFile.Path);
            
            var modGroup = new LoadoutItemGroup.New(transaction, out var modGroupEntityId)
            {
                IsGroup = true,
                LoadoutItem = new LoadoutItem.New(transaction, modGroupEntityId)
                {
                    Name = moduleInfo.Name,
                    LoadoutId = loadout,
                    ParentId = loadoutGroup,
                },
            };
            
            EntityId? manifest = null;
            void AddFile(RelativePath source, RelativePath destination)
            {
                if (destinations.TryGetValue(destination, out var previous))
                {
                    if (previous != source) throw new InvalidDataException(string.Format(UiText.DuplicateModule, destination));
                    return;
                }
                destinations.Add(destination, source);
                var file = files[source];
                var isManifest = file.Id == moduleInfoFile.Id;
                var id = AddFileToModule(transaction, loadout, file, destination, modGroup, isManifest);
                if (isManifest) manifest = id;
            }

            var moduleFiles = files.Keys.Where(x => x.InFolder(parent)).Select(x => x.ToString()).ToArray();
            var instructions = launcherManager.InstallModuleContent(moduleFiles, [moduleInfoWithPath]).Instructions;
            foreach (var copy in instructions.OfType<CopyInstallInstruction>())
                AddFile(copy.Source, copy.Destination);

            // The launcher can return identical instructions for several PC stores.
            // Prefer native binaries. Only alias directories for single-platform packages.
            var binaries = instructions.OfType<CopyStoreInstallInstruction>().ToArray();
            var hasNative = binaries.Any(copy => (copy.Store == GameStore.Xbox) == xbox);
            foreach (var copy in binaries)
            {
                if (hasNative && (copy.Store == GameStore.Xbox) != xbox) continue;
                var destination = copy.Destination;
                if (!hasNative)
                {
                    destination = xbox
                        ? destination.Replace("Win64_Shipping_Client", "Gaming.Desktop.x64_Shipping_Client", StringComparison.OrdinalIgnoreCase)
                        : destination.Replace("Gaming.Desktop.x64_Shipping_Client", "Win64_Shipping_Client", StringComparison.OrdinalIgnoreCase);
                }
                AddFile(copy.Source, destination);
            }


            _ = new BannerlordModuleLoadoutItem.New(transaction, modGroupEntityId)
            {
                ModuleInfoId = manifest ?? throw new InvalidDataException(UiText.BannerlordInvalidManifest),
                LoadoutItemGroup = modGroup,
            };
        }

        return new Success();
    }

    private static EntityId AddFileToModule(ITransaction transaction, Loadout.ReadOnly loadout,
        LibraryArchiveFileEntry.ReadOnly fileEntry, RelativePath destination, LoadoutItemGroup.New modGroup, bool isManifest)
    {
        var to = new GamePath(LocationId.Game, destination);
        var loadoutFile = new LoadoutFile.New(transaction, out var entityId)
        {
            Hash = fileEntry.AsLibraryFile().Hash,
            Size = fileEntry.AsLibraryFile().Size,
            LoadoutItemWithTargetPath = new LoadoutItemWithTargetPath.New(transaction, entityId)
            {
                TargetPath = to.ToGamePathParentTuple(loadout.Id),
                LoadoutItem = new LoadoutItem.New(transaction, entityId)
                {
                    Name = fileEntry.AsLibraryFile().FileName,
                    LoadoutId = loadout,
                    ParentId = modGroup,
                },
            },
        };

        if (!isManifest) return entityId;

        _ = new ModuleInfoFileLoadoutFile.New(transaction, entityId)
        {
            IsModuleInfoFile = true,
            LoadoutFile = loadoutFile,
        };
        return entityId;
    }

    private async ValueTask<List<ValueTuple<LibraryArchiveFileEntry.ReadOnly, ModuleInfoExtended>>> GetModuleInfoFiles(
        LibraryArchive.ReadOnly libraryArchive,
        CancellationToken cancellationToken)
    {
        var results = new List<(LibraryArchiveFileEntry.ReadOnly, ModuleInfoExtended)>();

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fileEntry in libraryArchive.Children)
        {
            if (fileEntry.Path.FileName != SubModuleFile) continue;
            await using var stream = await _fileStore.GetFileStream(fileEntry.AsLibraryFile().Hash, token: cancellationToken);
            var module = Helpers.ReadModule(stream);
            if (!ids.Add(module.Id)) throw new InvalidDataException(string.Format(UiText.DuplicateModule, module.Id));
            results.Add((fileEntry, module));
        }

        return results;
    }
}
