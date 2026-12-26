using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using DynamicData.Kernel;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Collections.Types;
using NexusMods.Abstractions.Collections.Json;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Games.FOMOD;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace NexusMods.Collections;

using CollectionMod = Mod;

[PublicAPI]
public class InstallCollectionDownloadJob : IJobDefinitionWithStart<InstallCollectionDownloadJob, LoadoutItemGroup.ReadOnly>
{
    public required ILogger Logger { get; init; }
    public required CollectionDownload.ReadOnly Item { get; init; }
    public required CollectionGroup.ReadOnly Group { get; init; }
    public required LoadoutId TargetLoadout { get; init; }
    public required CollectionMod CollectionMod { get; init; }
    public required NexusModsCollectionLibraryFile.ReadOnly SourceCollection { get; init; }
    private LibraryArchive.ReadOnly SourceCollectionArchive => SourceCollection.AsLibraryFile().ToLibraryArchive();

    public required IServiceProvider ServiceProvider { get; init; }
    public required IConnection Connection { get; init; }
    public required IFileStore FileStore { get; init; }
    public required ILibraryService LibraryService { get; init; }
    public required ILoadoutManager LoadoutManager { get; init; }

    public ILibraryItemInstaller? FallbackInstaller { get; init; }
    public Optional<GamePath> FallbackCollectionInstallDirectory { get; init; }

    private bool Standalone { get; init; }

    public static async ValueTask<InstallCollectionDownloadJob> Create(
        IServiceProvider serviceProvider,
        LoadoutId targetLoadout,
        CollectionDownload.ReadOnly download,
        CancellationToken cancellationToken)
    {
        var connection = serviceProvider.GetRequiredService<IConnection>();
        connection.Db.RequireWritableProfile(targetLoadout);

        var optionalCollectionGroup = CollectionDownloader.GetCollectionGroup(download.CollectionRevision, targetLoadout, connection.Db);
        if (!optionalCollectionGroup.HasValue) throw new InvalidOperationException("Collection must exist!");
        var collectionGroup = optionalCollectionGroup.Value.AsCollectionGroup();

        var sourceCollection = serviceProvider.GetRequiredService<CollectionDownloader>().GetLibraryFile(download.CollectionRevision);
        connection.Db.RequireAvailableArchive(LibraryItemId.From(sourceCollection.Id), readDescriptor: true);
        var nexusModsLibrary = serviceProvider.GetRequiredService<NexusModsLibrary>();

        var root = await nexusModsLibrary.ParseCollectionJsonFile(sourceCollection, cancellationToken);
        var domains = serviceProvider.GetRequiredService<IGameDomainToGameIdMappingCache>();
        var collectionMod = CollectionInstallSelection.RequireMod(download, root, domains);

        return new InstallCollectionDownloadJob
        {
            Logger = serviceProvider.GetRequiredService<ILogger<InstallCollectionDownloadJob>>(),
            Item = download,
            Standalone = true,
            CollectionMod = collectionMod,
            Group = collectionGroup,
            TargetLoadout = targetLoadout,
            SourceCollection = sourceCollection,

            ServiceProvider = serviceProvider,
            Connection = connection,
            FileStore = serviceProvider.GetRequiredService<IFileStore>(),
            LibraryService = serviceProvider.GetRequiredService<ILibraryService>(),
            LoadoutManager = serviceProvider.GetRequiredService<ILoadoutManager>(),
        };
    }

    /// <inheritdoc/>
    public async ValueTask<LoadoutItemGroup.ReadOnly> StartAsync(IJobContext<InstallCollectionDownloadJob> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var token = context.CancellationToken;
        token.ThrowIfCancellationRequested();
        // A row click is an installation of a one-item selection. Let the collection
        // job acquire the same lock as a batch, recheck the revision and apply its
        // rules. Children created by InstallCollectionJob already run under the lock.
        if (Standalone)
        {
            var monitor = ServiceProvider.GetRequiredService<IJobMonitor>();
            var task = InstallCollectionJob.Create(ServiceProvider, TargetLoadout, SourceCollection,
                Item.CollectionRevision, [Item], expectedGroup: Group.Id);
            var parent = await monitor.AwaitJobAsync(task, token).ConfigureAwait(false);
            var db = Connection.Db;
            var status = CollectionDownloader.GetStatus(Item.Rebase(db), parent.AsCollectionGroup(), db);
            if (!status.IsInstalled(out var installed))
                throw new InvalidDataException("The requested collection item was not installed");
            return LoadoutItemGroup.Load(db, installed.Id);
        }

        var current = Connection.Db;
        current.RequireWritableItem(Group.Id, TargetLoadout);
        current.RequireAvailableArchive(LibraryItemId.From(SourceCollection.Id), readDescriptor: true);
        if (Item.TryGetAsCollectionDownloadBundled(out var bundled))
        {
            if (CollectionMod.Patches.Count > 0)
                throw new InvalidDataException("A bundled mod cannot apply archive patches.");
            return await InstallBundledModAsync(bundled, token).ConfigureAwait(false);
        }

        var file = GetLibraryFile(Item, current);
        current.RequireAvailableArchive(LibraryItemId.From(file.Id));
        PatchedFile[] patchedFiles = [];
        if (CollectionMod.Patches.Count > 0)
        {
            if (!file.TryGetAsLibraryArchive(out var archive)) throw new NotSupportedException("Expected an archive");
            current.RequireWritableSubtree(Group.Id, TargetLoadout);
            patchedFiles = await PatchFilesAsync(archive, token).ConfigureAwait(false);
        }

        if (CollectionMod.Hashes.Length > 0)
            return await InstallReplicatedModAsync(file, patchedFiles, token).ConfigureAwait(false);

        var pending = patchedFiles.Length != 0;
        var resume = pending ? FindPendingGroup(file) : null;
        var group = resume ?? await (CollectionMod.Choices is { Type: ChoicesType.fomod }
            ? InstallFomodWithPredefinedChoicesAsync(file, pending, token)
            : InstallLibraryItemAsync(file, pending, token)).ConfigureAwait(false);

        if (!pending) return group;
        token.ThrowIfCancellationRequested();
        using var tx = Connection.BeginTransaction();
        ProtectSources(tx, file);
        tx.ProtectSubtree(Connection.Db, group.Id, TargetLoadout);

        tx.Add(new PublishPatches(this, group.Id, file, patchedFiles, token));
        var result = await tx.Commit().ConfigureAwait(false);
        return LoadoutItemGroup.Load(result.Db, group.Id);
    }

    private void ProtectSources(ITransaction tx, LibraryFile.ReadOnly? file = null)
    {
        var db = Connection.Db;
        tx.ProtectItem(db, Group.Id, TargetLoadout);
        tx.ProtectAvailableArchive(db, LibraryItemId.From(SourceCollection.Id), readDescriptor: true);
        if (file is { } input) tx.ProtectAvailableArchive(db, LibraryItemId.From(input.Id));
    }

    private sealed class PatchSource(InstallCollectionDownloadJob job, LibraryFile.ReadOnly archive,
        CancellationToken cancellationToken) : ITxFunction
    {
        private readonly NexusModsLibrary _library = job.ServiceProvider.GetRequiredService<NexusModsLibrary>();

        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectionInstallSelection.ValidatePatchSource(basis, job, archive, _library);
        }
    }

    // The installer may remap paths. Hash alone is only safe when it names a single
    // child, and the list can change between staging and resuming an installation.
    private sealed class PublishPatches(InstallCollectionDownloadJob job, EntityId groupId,
        LibraryFile.ReadOnly archive, PatchedFile[] patches, CancellationToken cancellationToken) : ITxFunction
    {
        private readonly PatchSource _source = new(job, archive, cancellationToken);

        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            _source.Apply(tx, basis);
            var link = LibraryLinkedLoadoutItem.Load(basis, groupId);
            if (!link.IsValid() || link.AsLoadoutItem().LoadoutId != job.TargetLoadout ||
                !link.AsLoadoutItem().IsDisabled || !link.AsLoadoutItem().HasParent() ||
                link.AsLoadoutItem().ParentId.Value != job.Group.Id || link.LibraryItem.Id != archive.Id ||
                !NexusCollectionItemLoadoutGroup.PendingDownload.Find(basis, job.Item).Contains(groupId) ||
                NexusCollectionItemLoadoutGroup.Download.TryGetValue(link, out _))
                throw new InvalidDataException("The pending collection member changed before its patches could be applied.");

            var children = link.AsLoadoutItemGroup().Children
                .Select(child => LoadoutFile.Load(basis, child.Id))
                .Where(file => file.IsValid())
                .ToLookup(file => (file.Hash, file.Size));
            var patched = new HashSet<EntityId>();
            foreach (var patch in patches)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var originals = children[(patch.OriginalFileHashes.XxHash3, patch.OriginalFileHashes.Size)];
                if (originals.Count() != 1 || !patched.Add(originals.Single().Id))
                    throw new InvalidDataException("A collection patch has no unambiguous installed target.");

                var id = originals.Single().Id;
                basis.RequireWritableItem(id, job.TargetLoadout);
                tx.Add(id, LoadoutFile.Hash, patch.PatchedFileHashes.XxHash3);
                tx.Add(id, LoadoutFile.Size, patch.PatchedFileHashes.Size);
            }

            tx.Retract(groupId, NexusCollectionItemLoadoutGroup.PendingDownload, job.Item);
            tx.Retract(groupId, LoadoutItem.Disabled, Null.Instance);
            job.AttachMembership(tx, groupId, pending: false);
        }
    }

    private string GroupName => CollectionMod.Source.LogicalFilename ?? CollectionMod.Name;

    private void AttachMembership(ITransaction tx, EntityId id, bool pending)
    {
        if (pending)
        {
            // Patches need the installer's committed file list. A restart at this
            // point must find the same group without exposing unpatched files.
            tx.Add(id, NexusCollectionItemLoadoutGroup.PendingDownload, Item);
            tx.Add(id, LoadoutItem.Disabled, Null.Instance);
            return;
        }

        tx.Add(id, NexusCollectionItemLoadoutGroup.Download, Item);
        tx.Add(id, NexusCollectionItemLoadoutGroup.IsRequired, Item.IsRequired);
    }

    private LoadoutItemGroup.ReadOnly? FindPendingGroup(LibraryFile.ReadOnly file)
    {
        var db = Connection.Db;
        var matches = NexusCollectionItemLoadoutGroup.PendingDownload.Find(db, Item)
            .Where(id =>
            {
                var candidate = LoadoutItem.Load(db, id);
                return candidate.IsValid() && candidate.HasParent() && candidate.ParentId.Value == Group.Id;
            })
            .ToArray();
        if (matches.Length == 0) return null;
        var link = LibraryLinkedLoadoutItem.Load(db, matches.Single());
        if (!link.IsValid() || link.LibraryItem.Id != file.Id || link.AsLoadoutItem().LoadoutId != TargetLoadout)
            throw new InvalidDataException("The partially installed collection item no longer matches its archive");
        return link.AsLoadoutItemGroup();
    }

    private Task<LoadoutItemGroup.ReadOnly> InstallLibraryItemAsync(LibraryFile.ReadOnly file, bool pending, CancellationToken token) =>
        LoadoutManager.InstallItemWrapper(TargetLoadout, async tx =>
        {
            ProtectSources(tx, file);
            var id = await LoadoutManager.StageInstallAsync(tx, file.AsLibraryItem(), TargetLoadout,
                Group.AsLoadoutItemGroup().LoadoutItemGroupId, GroupName, FallbackInstaller, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            AttachMembership(tx, id, pending);
            return id;
        });

    private Task<LoadoutItemGroup.ReadOnly> InstallBundledModAsync(CollectionDownloadBundled.ReadOnly download, CancellationToken token) =>
        LoadoutManager.InstallItemWrapper(TargetLoadout, tx =>
    {
        ProtectSources(tx);
        // Bundled mods are found inside the collection archive, so we'll have to find the files that are prefixed with the mod's source file expression.
        var prefixPath = RelativePath.FromUnsanitizedInput("bundled").Join(download.BundledPath);
        var prefixFiles = SourceCollectionArchive.Children.Where(f => f.Path.InFolder(prefixPath)).ToArray();

        if (prefixFiles.Length == 0)
            throw new InvalidDataException("The collection archive is missing a bundled mod");

        var modGroup = new NexusCollectionBundledLoadoutGroup.New(tx, out var id)
        {
            CollectionLibraryFileId = SourceCollection,
            BundleDownloadId = download,
            NexusCollectionItemLoadoutGroup = new NexusCollectionItemLoadoutGroup.New(tx, id)
            {
                IsRequired = download.AsCollectionDownload().IsRequired,
                DownloadId = download.AsCollectionDownload(),
                LoadoutItemGroup = new LoadoutItemGroup.New(tx, id)
                {
                    IsGroup = true,
                    LoadoutItem = new LoadoutItem.New(tx, id)
                    {
                        Name = GroupName,
                        LoadoutId = TargetLoadout,
                        ParentId = Group.Id,
                    },
                },
            },
        };

        // NOTE(erri120): for details see https://github.com/Nexus-Mods/NexusMods.App/issues/2630#issuecomment-2653787872
        var parentPath = FallbackCollectionInstallDirectory.ValueOr(() => new GamePath(LocationId.Game, ""));

        foreach (var file in prefixFiles)
        {
            token.ThrowIfCancellationRequested();
            // Remove the prefix path from the file path
            var fixedPath = file.Path.RelativeTo(prefixPath);

            // Fill out the rest of the file information
            _ = new LoadoutFile.New(tx, out var fileId)
            {
                Hash = file.AsLibraryFile().Hash,
                Size = file.AsLibraryFile().Size,
                LoadoutItemWithTargetPath = new LoadoutItemWithTargetPath.New(tx, fileId)
                {
                    TargetPath = (fileId, parentPath.LocationId, parentPath.Path.Join(fixedPath)),
                    LoadoutItem = new LoadoutItem.New(tx, fileId)
                    {
                        Name = file.Path,
                        LoadoutId = TargetLoadout,
                        ParentId = modGroup.Id,
                    },
                },
            };
        }

        return Task.FromResult(LoadoutItemGroupId.From(id.Value));
    });

    /// <summary>
    /// This is how we should get a fomod installer. We don't want to get it from DI or new it up, because
    /// the game may set custom target folders or other settings. So we'll have to get the game instance
    /// and find the installer that matches the type 
    /// </summary>
    private FomodXmlInstaller GetFomodXmlInstaller(CancellationToken cancellationToken)
    {
        var loadout = Loadout.Load(Connection.Db, TargetLoadout);
        var game = loadout.InstallationInstance.GetGame();
        var installer = game.LibraryItemInstallers.OfType<FomodXmlInstaller>().FirstOrDefault();

        return installer ?? throw new InvalidOperationException("FomodXmlInstaller not found");
    }

    /// <summary>
    /// Install a fomod with predefined choices.
    /// </summary>
    private Task<LoadoutItemGroup.ReadOnly> InstallFomodWithPredefinedChoicesAsync(
        LibraryFile.ReadOnly libraryFile, bool pending, CancellationToken cancellationToken) => LoadoutManager.InstallItemWrapper(TargetLoadout, async tx =>
    {
        ProtectSources(tx, libraryFile);
        if (!libraryFile.TryGetAsLibraryArchive(out var libraryArchive)) throw new NotSupportedException();

        var fomodInstaller = GetFomodXmlInstaller(cancellationToken);

        var loadoutItemGroup = new LoadoutItemGroup.New(tx, out var id)
        {
            IsGroup = true,
            LoadoutItem = new LoadoutItem.New(tx, id)
            {
                Name = GroupName,
                LoadoutId = TargetLoadout,
                ParentId = Group.Id,
            },
        };

        AttachMembership(tx, id, pending);
        _ = new LibraryLinkedLoadoutItem.New(tx, id)
        {
            LibraryItemId = libraryFile.AsLibraryItem(),
            LoadoutItemGroup = loadoutItemGroup,
        };

        var loadout = new Loadout.ReadOnly(Connection.Db, TargetLoadout);

        var options = CollectionMod.Choices!.Options;
        await fomodInstaller.ExecuteAsync(libraryArchive, loadoutItemGroup, tx, loadout, options, cancellationToken: cancellationToken);

        return loadoutItemGroup;
    });

    // Only replicated downloads use the MD5-to-destination map. Limit the work
    // to these archives and include both the initial and patched file hashes.
    private async Task<ConcurrentDictionary<Md5Value, HashMapping>> ReadMappingsAsync(
        LibraryFile.ReadOnly libraryFile, PatchedFile[] patchedFiles, CancellationToken cancellationToken)
    {
        if (!libraryFile.TryGetAsLibraryArchive(out var libraryArchive))
            throw new NotSupportedException("Expected an archive");

        if (CollectionMod.Hashes.Select(pair => pair.Path).Distinct().Count() != CollectionMod.Hashes.Length)
            throw new InvalidDataException("The collection maps multiple files to the same destination.");
        var hashes = new ConcurrentDictionary<Md5Value, HashMapping>();
        await Parallel.ForEachAsync(libraryArchive.Children, cancellationToken, async (child, token) =>
        {
            var file = child.AsLibraryFile();
            var stream = await FileStore.GetFileStream(file.Hash, token).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                var md5 = await Md5Hasher.HashAsync(stream, cancellationToken: token).ConfigureAwait(false);
                hashes[md5] = new HashMapping { Hash = file.Hash, Size = file.Size };
            }
        }).ConfigureAwait(false);

        var destinations = CollectionMod.Hashes.ToLookup(pair => pair.MD5);
        var uses = new Dictionary<Md5Value, int>();
        foreach (var patchedFile in patchedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var original = patchedFile.OriginalFileHashes;
            var patched = patchedFile.PatchedFileHashes;
            if (!hashes.TryGetValue(original.Md5, out var source) || source.Hash != original.XxHash3 || source.Size != original.Size)
                throw new InvalidDataException("The archive is missing the declared patch source.");
            var count = uses[patched.Md5] = uses.GetValueOrDefault(patched.Md5) + 1;
            if (destinations[patched.Md5].Count() < count)
                throw new InvalidDataException("The collection omits a patched file from its installation map.");

            hashes[patched.Md5] = new HashMapping { Hash = patched.XxHash3, Size = patched.Size };
        }

        return hashes;
    }

    private Task<LoadoutItemGroup.ReadOnly> InstallReplicatedModAsync(
        LibraryFile.ReadOnly libraryFile, PatchedFile[] patchedFiles, CancellationToken cancellationToken) => LoadoutManager.InstallItemWrapper(TargetLoadout, async tx =>
    {
        ProtectSources(tx, libraryFile);
        var hashes = await ReadMappingsAsync(libraryFile, patchedFiles, cancellationToken).ConfigureAwait(false);
        if (patchedFiles.Length != 0) tx.Add(new PatchSource(this, libraryFile, cancellationToken));
        var group = new NexusCollectionReplicatedLoadoutGroup.New(tx, out var id)
        {
            IsReplicated = true,
            NexusCollectionItemLoadoutGroup = new NexusCollectionItemLoadoutGroup.New(tx, id)
            {
                DownloadId = Item,
                IsRequired = Item.IsRequired,
                LoadoutItemGroup = new LoadoutItemGroup.New(tx, id)
                {
                    IsGroup = true,
                    LoadoutItem = new LoadoutItem.New(tx, id)
                    {
                        Name = GroupName,
                        LoadoutId = TargetLoadout,
                        ParentId = Group.Id,
                    },
                },
            },
        };

        _ = new LibraryLinkedLoadoutItem.New(tx, id)
        {
            LibraryItemId = libraryFile.AsLibraryItem(),
            LoadoutItemGroup = group.GetNexusCollectionItemLoadoutGroup(tx).GetLoadoutItemGroup(tx),
        };

        foreach (var pair in CollectionMod.Hashes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!hashes.TryGetValue(pair.MD5, out var libraryItem))
                throw new InvalidOperationException("The hash was not found in the archive.");

            _ = new LoadoutFile.New(tx, out var fileId)
            {
                Hash = libraryItem.Hash,
                Size = libraryItem.Size,
                LoadoutItemWithTargetPath = new LoadoutItemWithTargetPath.New(tx, fileId)
                {
                    TargetPath = (fileId, LocationId.Game, pair.Path),
                    LoadoutItem = new LoadoutItem.New(tx, fileId)
                    {
                        Name = pair.Path,
                        LoadoutId = TargetLoadout,
                        ParentId = group.Id,
                    },
                },
            };
        }

        return group.Id;
    });

    private async ValueTask<PatchedFile[]> PatchFilesAsync(LibraryArchive.ReadOnly srcArchive, CancellationToken cancellationToken)
    {
        var srcFiles = srcArchive.Children.ToFrozenDictionary(static x => x.Path, static x => x.AsLibraryFile());
        var collectionFiles = SourceCollectionArchive.Children.ToFrozenDictionary(static x => x.Path, static x => x.AsLibraryFile());

        var patches = CollectionMod.Patches.ToArray();
        var results = new ValueTuple<PatchedFile, MemoryStream>[patches.Length];

        await Parallel.ForAsync(fromInclusive: 0, toExclusive: patches.Length, cancellationToken: cancellationToken, async (i, innerCancellationToken) =>
        {
            var patch = patches[i];
            var result = await PatchFile(patch.Key, patch.Value, srcFiles, collectionFiles, cancellationToken: innerCancellationToken);
            results[i] = result;
        });

        var archivedFileEntries = results.Select(static tuple => new ArchivedFileEntry(
            StreamFactory: new MemoryStreamFactory(name: tuple.Item1.FileName, stream: tuple.Item2),
            Hash: tuple.Item1.PatchedFileHashes.XxHash3,
            Size: tuple.Item1.PatchedFileHashes.Size
        )).ToArray();

        var db = Connection.Db;
        db.RequireWritableSubtree(Group.Id, TargetLoadout);
        db.RequireAvailableArchive(LibraryItemId.From(SourceCollection.Id), readDescriptor: true);
        db.RequireAvailableArchive(LibraryItemId.From(srcArchive.Id));
        cancellationToken.ThrowIfCancellationRequested();
        await FileStore.BackupFiles(archivedFileEntries, deduplicate: true, token: cancellationToken);

        if (ApplicationConstants.IsDebug)
        {
            foreach (var result in results)
            {
                var (patchedFile, _) = result;
                var hash = patchedFile.PatchedFileHashes.XxHash3;
                var hasFile = await FileStore.HaveFile(hash);
                Debug.Assert(hasFile, "expected the file store to have the file it just backed up...");
            }
        }

        return results.Select(static x => x.Item1).ToArray();
    }

    private record struct PatchedFile(RelativePath FileName, MultiHash PatchedFileHashes, MultiHash OriginalFileHashes);

    private async ValueTask<(PatchedFile, MemoryStream)> PatchFile(
        RelativePath srcPath,
        Crc32Value expectedHash,
        FrozenDictionary<RelativePath, LibraryFile.ReadOnly> srcFiles,
        FrozenDictionary<RelativePath, LibraryFile.ReadOnly> collectionFiles,
        CancellationToken cancellationToken)
    {
        if (!srcFiles.TryGetValue(srcPath, out var srcFile)) throw new KeyNotFoundException($"Collection download archive doesn't contain file `{srcPath}`");

        var patchName = RelativePath.FromUnsanitizedInput($"patches/{CollectionMod.Name}/{srcPath}.diff");
        if (!collectionFiles.TryGetValue(patchName, out var patchFile)) throw new KeyNotFoundException($"Collection archive doesn't contain file `{patchName}`");

        var patchedFileStream = new MemoryStream(capacity: (int)srcFile.Size.Value);
        var (originalFileHashes, patchedFileHashes) = await PatchFile(fileToPatch: srcFile, patchDataFile: patchFile, expectedHash: expectedHash, outputStream: patchedFileStream, cancellationToken: cancellationToken);

        var patchedFile = new PatchedFile(
            FileName: srcPath,
            PatchedFileHashes: patchedFileHashes,
            OriginalFileHashes: originalFileHashes
        );

        Debug.Assert(Size.FromLong(patchedFileStream.Length) == patchedFileHashes.Size.Value);
        Logger.LogDebug("Patching result: `{PatchedFile}`", patchedFile);

        patchedFileStream.Position = 0;
        return (patchedFile, patchedFileStream);
    }

    private async ValueTask<(MultiHash OriginalFileHashes, MultiHash PatchedFileHashes)> PatchFile(LibraryFile.ReadOnly fileToPatch, LibraryFile.ReadOnly patchDataFile, Crc32Value expectedHash, Stream outputStream, CancellationToken cancellationToken)
    {
        await using var inputStream = await FileStore.GetFileStream(fileToPatch.Hash, token: cancellationToken);

        var originalFileHashes = await MultiHasher.HashStream(inputStream, cancellationToken: cancellationToken);
        if (originalFileHashes.Crc32 != expectedHash.Value) throw new InvalidOperationException("The source file's CRC32 hash does not match the expected hash.");

        inputStream.Position = 0;

        var patchData = await FileStore.Load(patchDataFile.Hash, token: cancellationToken);
        PatchFile(inputStream, patchData, outputStream);

        outputStream.Position = 0;
        var patchedFileHashes = await MultiHasher.HashStream(outputStream, cancellationToken: cancellationToken);

        return (originalFileHashes, patchedFileHashes);
    }

    private static void PatchFile(Stream inputStream, byte[] patchData, Stream outputStream)
    {
        // NOTE(erri120): This patching library is kinda ass, the API isn't async, they create this memory stream multiple times, and generally allocate a bunch of memory.
        // I wouldn't be surprised if this line will show up in memory and performance diagnosers.
        BsDiff.BinaryPatch.Apply(inputStream, openPatchStream: () => new MemoryStream(patchData, writable: false), outputStream);
    }

    private LibraryFile.ReadOnly GetLibraryFile(CollectionDownload.ReadOnly download, IDb db)
    {
        var status = CollectionDownloader.GetStatus(download, Group, db);
        if (status.IsInLibrary(out var libraryItem)) return GetLibraryFile(libraryItem, download);

        if (status.IsInstalled(out var loadoutItem))
        {
            var libraryLinkedLoadoutItem = LibraryLinkedLoadoutItem.Load(loadoutItem.Db, loadoutItem.Id);
            if (!libraryLinkedLoadoutItem.IsValid()) throw new NotSupportedException($"Expected loadout item `{loadoutItem.Name}` for download `{download.Name}` (index={download.ArrayIndex}) to be linked to a library item");
            return GetLibraryFile(libraryLinkedLoadoutItem.LibraryItem, download);
        }

        throw new NotSupportedException($"Status for download `{download.Name}` (index={download.ArrayIndex}) is {status.Value.Index}");
    }

    private static LibraryFile.ReadOnly GetLibraryFile(LibraryItem.ReadOnly libraryItem, CollectionDownload.ReadOnly download)
    {
        if (!libraryItem.TryGetAsLibraryFile(out var libraryFile))
            throw new NotSupportedException($"Expected library item `{libraryItem.Name}` for download `{download.Name}` (index={download.ArrayIndex}) to be a library file");
        return libraryFile;
    }
}
