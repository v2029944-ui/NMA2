using System.Diagnostics;
using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Collections.Json;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Collections;

using ModAndDownload = (Mod Mod, CollectionDownload.ReadOnly Download);

/// <summary>
/// Job for installing a collection.
/// </summary>
public class InstallCollectionJob : IJobDefinitionWithStart<InstallCollectionJob, NexusCollectionLoadoutGroup.ReadOnly>
{
#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
    public required NexusModsCollectionLibraryFile.ReadOnly SourceCollection { get; init; }
    public required CollectionRevisionMetadata.ReadOnly RevisionMetadata { get; init; }
    public required CollectionDownload.ReadOnly[] Items { get; init; }

    public required IServiceProvider ServiceProvider { get; init; }
    public required IFileStore FileStore { get; init; }
    public required ILibraryService LibraryService { get; init; }
    public required ILoadoutManager LoadoutManager { get; init; }
    public required IConnection Connection { get; init; }
    public required LoadoutId TargetLoadout { get; init; }
    public required NexusModsLibrary NexusModsLibrary { get; init; }
    public required ILogger Logger { get; init; }
#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member

    private EntityId? ExpectedGroup { get; init; }

    /// <summary>
    /// Factory.
    /// </summary>
    public static IJobTask<InstallCollectionJob, NexusCollectionLoadoutGroup.ReadOnly> Create(
        IServiceProvider provider,
        LoadoutId target,
        NexusModsCollectionLibraryFile.ReadOnly source,
        CollectionRevisionMetadata.ReadOnly revisionMetadata,
        CollectionDownload.ReadOnly[] items) =>
        Create(provider, target, source, revisionMetadata, items, expectedGroup: null);

    internal static IJobTask<InstallCollectionJob, NexusCollectionLoadoutGroup.ReadOnly> Create(
        IServiceProvider provider,
        LoadoutId target,
        NexusModsCollectionLibraryFile.ReadOnly source,
        CollectionRevisionMetadata.ReadOnly revisionMetadata,
        CollectionDownload.ReadOnly[] items,
        EntityId? expectedGroup)
    {
        var connection = provider.GetRequiredService<IConnection>();
        connection.Db.RequireWritableProfile(target);

        var monitor = provider.GetRequiredService<IJobMonitor>();

        var job = new InstallCollectionJob
        {
            Items = [.. items],
            ExpectedGroup = expectedGroup,
            TargetLoadout = target,
            SourceCollection = source,
            RevisionMetadata = revisionMetadata,
            ServiceProvider = provider,
            Connection = connection,
            FileStore = provider.GetRequiredService<IFileStore>(),
            LibraryService = provider.GetRequiredService<ILibraryService>(),
            LoadoutManager = provider.GetRequiredService<ILoadoutManager>(),
            NexusModsLibrary = provider.GetRequiredService<NexusModsLibrary>(),
            Logger = provider.GetRequiredService<ILogger<InstallCollectionJob>>(),
        };

        return monitor.Begin<InstallCollectionJob, NexusCollectionLoadoutGroup.ReadOnly>(job);
    }

    /// <summary>
    /// Installs the collection.
    /// </summary>
    public async ValueTask<NexusCollectionLoadoutGroup.ReadOnly> StartAsync(IJobContext<InstallCollectionJob> context)
    {
        Logger.LogInformation("Starting installation of `{CollectionName}/{RevisionNumber}`", RevisionMetadata.Collection.Name, RevisionMetadata.RevisionNumber);

        ArgumentNullException.ThrowIfNull(context);
        var coordinator = ServiceProvider.GetRequiredService<CollectionDownloader>();
        var token = context.CancellationToken;
        using var gate = await coordinator.AcquireAsync(RevisionMetadata.Collection.Slug, token).ConfigureAwait(false);

        // The previous attempt may have created the group while this job was waiting.
        var db = Connection.Db;
        var loadout = db.RequireWritableProfile(TargetLoadout);
        if (!loadout.IsValid() || loadout.InstallationInstance.Game is not IGame game ||
            game.NexusModsGameId != RevisionMetadata.Collection.GameId)
            throw new InvalidOperationException("The collection does not match the selected profile");

        var selection = new CollectionInstallSelection(this, token);
        selection.Validate(db);
        var revision = RevisionMetadata.Rebase(db);
        var file = SourceCollection.Rebase(db);

        var current = CollectionDownloader.GetCollectionGroup(revision, TargetLoadout, db);
        if (ExpectedGroup is { } expected && (!current.HasValue || current.Value.Id != expected))
            throw new InvalidDataException("The collection group changed while the install was queued");
        if (current.HasValue) db.RequireWritableSubtree(current.Value.Id, TargetLoadout);
        if (current.HasValue && current.Value.LibraryFile.Id != file.Id)
            throw new InvalidDataException("The installed collection uses a different descriptor.");
        var parent = current.Convert(static x => x.AsCollectionGroup());
        var requested = Items.Select(item => item.Rebase(db)).ToArray();
        if (requested.Any(item => !item.IsValid() || item.CollectionRevision.Id != revision.Id))
            throw new InvalidDataException("A requested file belongs to a different collection revision");

        var items = requested.Where(item => !CollectionDownloader.GetStatus(item, parent, db).IsInstalled(out _)).ToArray();
        // Keep the initial setup flag on the group itself, so a restart after the last
        // child commit can still finish applying rules. A completed group belongs to
        // the user: a duplicate request must not enable it or reset manual priorities.
        var needsSetup = !current.HasValue || current.Value.IsSetupPending;
        if (items.Length == 0 && current.HasValue && !needsSetup) return current.Value;

        var skipCount = Items.Length - items.Length;
        if (skipCount > 0) Logger.LogInformation("Skipping `{Count}` already installed items for `{CollectionName}/{RevisionNumber}`", skipCount, RevisionMetadata.Collection.Name, RevisionMetadata.RevisionNumber);

        var root = await NexusModsLibrary.ParseCollectionJsonFile(file, token).ConfigureAwait(false);
        selection.Validate(Connection.Db);
        var modsAndDownloads = GatherDownloads(items, root, ServiceProvider.GetRequiredService<IGameDomainToGameIdMappingCache>());

        if (!CollectionDownloader.IsFullyDownloaded(items, db))
            throw new InvalidOperationException("The collection hasn't fully been downloaded!");

        NexusCollectionLoadoutGroup.ReadOnly collectionGroup;
        token.ThrowIfCancellationRequested();
        if (current.HasValue)
        {
            collectionGroup = current.Value;
        }
        else
        {
            using var tx = Connection.BeginTransaction();
            tx.ProtectProfile(db, TargetLoadout);
            var group = new NexusCollectionLoadoutGroup.New(tx, out var id)
            {
                CollectionId = revision.Collection,
                RevisionId = revision,
                LibraryFileId = file,
                CollectionGroup = new CollectionGroup.New(tx, id)
                {
                    IsReadOnly = true,
                    LoadoutItemGroup = new LoadoutItemGroup.New(tx, id)
                    {
                        IsGroup = true,
                        LoadoutItem = new LoadoutItem.New(tx, id)
                        {
                            Name = revision.Collection.Name,
                            LoadoutId = TargetLoadout,
                            IsDisabled = true,
                        },
                    },
                },
            };

            tx.Add(selection);
            tx.Add(id, NexusCollectionLoadoutGroup.SetupPending, Null.Instance);
            var groupResult = await tx.Commit().ConfigureAwait(false);
            collectionGroup = groupResult.Remap(group);
        }

        var fallbackInstaller = FallbackCollectionDownloadInstaller.Create(ServiceProvider, loadout, game);

        var monitor = ServiceProvider.GetRequiredService<IJobMonitor>();
        await Parallel.ForEachAsync(modsAndDownloads, token, async (modAndDownload, itemToken) =>
        {
            try
            {
                Logger.LogDebug("Installing `{DownloadName}` (index={Index}) into `{CollectionName}/{RevisionNumber}`", modAndDownload.Mod.Name, modAndDownload.Download.ArrayIndex, RevisionMetadata.Collection.Name, RevisionMetadata.RevisionNumber);
                itemToken.ThrowIfCancellationRequested();
                var task = InstallMod(modAndDownload, collectionGroup, file, fallbackInstaller,
                    game.GetFallbackCollectionInstallDirectory(loadout.InstallationInstance));
                await monitor.AwaitJobAsync(task, itemToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (itemToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                Logger.LogError(e, "Failed to install `{DownloadName}` (index={Index}) into `{CollectionName}/{RevisionNumber}`", modAndDownload.Mod.Name, modAndDownload.Download.ArrayIndex, RevisionMetadata.Collection.Name, RevisionMetadata.RevisionNumber);
            }
        }).ConfigureAwait(false);

        token.ThrowIfCancellationRequested();
        var allRequiredItems = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var installed = Connection.Db;
        selection.Validate(installed);
        var allRequiredItemsInstalled = allRequiredItems.All(item => CollectionDownloader
            .GetStatus(item, collectionGroup.AsCollectionGroup(), installed)
            .IsInstalled(out _));

        // Initial setup owns the order. A later optional install must preserve local
        // conflict priorities on existing members, including a disabled parent.
        if (needsSetup && allRequiredItemsInstalled)
            await LoadoutManager.ApplyCollectionDownloadRules(collectionGroup).ConfigureAwait(false);
        if (allRequiredItemsInstalled && !needsSetup) return collectionGroup.Rebase(Connection.Db);

        using var finish = Connection.BeginTransaction();
        finish.ProtectSubtree(installed, collectionGroup.Id, TargetLoadout);
        finish.Add(selection);
        if (allRequiredItemsInstalled)
        {
            finish.Retract(collectionGroup.Id, LoadoutItem.Disabled, Null.Instance);
            finish.Retract(collectionGroup.Id, NexusCollectionLoadoutGroup.SetupPending, Null.Instance);
        }
        else
        {
            finish.Add(collectionGroup.Id, LoadoutItem.Disabled, Null.Instance);
        }

        var result = await finish.Commit().ConfigureAwait(false);
        return NexusCollectionLoadoutGroup.Load(result.Db, collectionGroup.Id);
    }

    private IJobTask<InstallCollectionDownloadJob, LoadoutItemGroup.ReadOnly> InstallMod(
        ModAndDownload modAndDownload,
        NexusCollectionLoadoutGroup.ReadOnly collectionGroup,
        NexusModsCollectionLibraryFile.ReadOnly file,
        ILibraryItemInstaller? fallbackInstaller,
        Optional<GamePath> fallbackCollectionInstallDirectory)
    {
        var monitor = ServiceProvider.GetRequiredService<IJobMonitor>();

        var job = new InstallCollectionDownloadJob
        {
            Logger = ServiceProvider.GetRequiredService<ILogger<InstallCollectionJob>>(),
            Item = modAndDownload.Download,
            CollectionMod = modAndDownload.Mod,
            Group = collectionGroup.AsCollectionGroup(),
            TargetLoadout = TargetLoadout,
            SourceCollection = file,

            ServiceProvider = ServiceProvider,
            Connection = Connection,
            FileStore = FileStore,
            LibraryService = LibraryService,
            LoadoutManager = LoadoutManager,

            FallbackInstaller = fallbackInstaller,
            FallbackCollectionInstallDirectory = fallbackCollectionInstallDirectory,
        };

        return monitor.Begin<InstallCollectionDownloadJob, LoadoutItemGroup.ReadOnly>(job);
    }

    private static List<ModAndDownload> GatherDownloads(CollectionDownload.ReadOnly[] items, CollectionRoot root,
        IGameDomainToGameIdMappingCache domains)
    {
        var map = items.ToDictionary(static download => download.ArrayIndex, static download => download);
        var list = new List<ModAndDownload>();

        foreach (var download in map.Values)
        {
            var mod = CollectionInstallSelection.RequireMod(download, root, domains);

            list.Add((mod, download));
        }

        return list;
    }
}
