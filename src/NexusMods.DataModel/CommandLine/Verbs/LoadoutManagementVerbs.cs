using NexusMods.Sdk.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileSystemGlobbing;
using NexusMods.Abstractions.Cli;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Rules;
using NexusMods.DataModel.Undo;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.ProxyConsole;

namespace NexusMods.DataModel.CommandLine.Verbs;

/// <summary>
/// Loadout management verbs for the commandline interface
/// </summary>
public static class LoadoutManagementVerbs
{
    /// <summary>
    /// Register the loadout management verbs
    /// </summary>
    /// <param name="services"></param>
    /// <returns></returns>
    public static IServiceCollection AddLoadoutManagementVerbs(this IServiceCollection services) =>
        services
            .AddModule("loadouts", UiText.CliModuleLoadouts)
            .AddModule("loadout", UiText.CliModuleLoadout)
            .AddModule("loadout groups", UiText.CliModuleLoadoutGroups)
            .AddModule("loadout group", UiText.CliModuleLoadoutGroup)
            .AddModule("loadout group items", UiText.CliModuleLoadoutGroupItems)
            .AddModule("loadout version", UiText.CliModuleLoadoutVersion)
            .AddVerb(() => SetVersion)
            .AddVerb(() => Synchronize)
            .AddVerb(() => InstallMod)
            .AddVerb(() => Reindex)
            .AddVerb(() => ListLoadouts)
            .AddVerb(() => BackupFiles)
            .AddVerb(() => ListGroupContents)
            .AddVerb(() => ListGroups)
            .AddVerb(() => DeleteGroupItems)
            .AddVerb(() => ListRevisions)
            .AddVerb(() => Revert);

    [Verb("loadout version set", nameof(UiText.CliVerbLoadoutVersionSet))]
    private static async Task<int> SetVersion([Injected] IRenderer renderer,
        [Option("l", "loadout", nameof(UiText.CliOptionGameVersionProfile))] Loadout.ReadOnly loadout,
        [Option("v", "version", nameof(UiText.CliOptionVersion))] string version,
        [Injected] IFileHashesService hasherService)
    {
        loadout = loadout.Db.Connection.Db.RequireWritableProfile(loadout.LoadoutId);
        if (!hasherService.TryGetLocatorIdsForVanityVersion(loadout.Installation.Store, VanityVersion.From(version), out var newCommonIds))
        {
            await renderer.Error("Version {0} not found", version);
            return -1;
        }

        // Get the actual version from the ids, so that we can sanitize the version string, and collapse multiple
        // versions into a single version string
        if (!hasherService.TryGetVanityVersion((loadout.Installation.Store, newCommonIds), out var actualVersion))
        {
            await renderer.Error("Version {0} not found", version);
            return -1;
        }

        using var tx = loadout.Db.Connection.BeginTransaction();

        tx.ProtectProfile(loadout.Db, loadout.LoadoutId);
        // Retract the old ids
        foreach (var existingId in loadout.LocatorIds)
            tx.Retract(loadout, Loadout.LocatorIds, existingId);
        // And the old version
        tx.Retract(loadout, Loadout.GameVersion, loadout.GameVersion);

        // Add the new ids and version
        foreach (var newId in newCommonIds)
            tx.Add(loadout, Loadout.LocatorIds, newId);

        tx.Add(loadout, Loadout.GameVersion, actualVersion);

        await tx.Commit();

        return 0;
    }

    [Verb("loadout synchronize", nameof(UiText.CliVerbLoadoutSynchronize))]
    private static async Task<int> Synchronize([Injected] IRenderer renderer,
        [Option("l", "loadout", nameof(UiText.CliOptionApply))] Loadout.ReadOnly loadout,
        [Injected] ISynchronizerService syncService)
    {
        loadout = loadout.Db.Connection.Db.RequireWritableProfile(loadout.LoadoutId);
        await syncService.Synchronize(loadout);
        return 0;
    }

    [Verb("loadout backup-game-files", nameof(UiText.CliVerbLoadoutBackupGameFiles))]
    private static async Task<int> BackupFiles(
        [Injected] IRenderer renderer,
        [Option("l", "loadout", nameof(UiText.CliOptionBackup))]
        Loadout.ReadOnly loadout,
        [Injected] IFileStore fileStore)
    {
        loadout = loadout.Db.Connection.Db.RequireWritableProfile(loadout.LoadoutId);
        var game = loadout.InstallationInstance.GetGame();
        var gameInstallation = loadout.InstallationInstance;
        var tree = await game.Synchronizer.BuildSyncTree(loadout);
        game.Synchronizer.ProcessSyncTree(tree);
        var toBackup = tree.Where(f => f.Value.HaveDisk &&
                                       !f.Value.Signature.HasFlag(Signature.DiskArchived) &&
                                       f.Value.SourceItemType == LoadoutSourceItemType.Game)
            .Select(f => (Path: gameInstallation.Locations.ToAbsolutePath(f.Key), f.Value.Disk.Size, f.Value.Disk.Hash))
            .ToArray();
        await renderer.TextLine("Backing up {0} files for a total of {1}", toBackup.Length, toBackup.Aggregate(Size.Zero, (a, b) => a + b.Size));

        var entries = toBackup.Select(f => new ArchivedFileEntry(new NativeFileStreamFactory(f.Path), f.Hash, f.Size)).ToArray();
        loadout.Db.Connection.Db.RequireWritableProfile(loadout.LoadoutId);
        await fileStore.BackupFiles(entries);
        return 0;
    }


    [Verb("loadout install", nameof(UiText.CliVerbLoadoutInstall))]
    private static async Task<int> InstallMod([Injected] IRenderer renderer,
        [Option("l", "loadout", nameof(UiText.CliOptionModProfile))] Loadout.ReadOnly loadout,
        [Option("f", "file", nameof(UiText.CliOptionModFile))] AbsolutePath file,
        [Option("n", "name", nameof(UiText.CliOptionModName))] string name,
        [Injected] ILibraryService libraryService,
        [Injected] ILoadoutManager loadoutManager,
        [Injected] CancellationToken token)
    {
        return await renderer.WithProgress(token, async () =>
        {
            loadout = loadout.Db.Connection.Db.RequireWritableProfile(loadout.LoadoutId);
            var localFile = await libraryService.AddLocalFile(file, loadout.Game.GameId);
            await loadoutManager.InstallItem(localFile.AsLibraryFile().AsLibraryItem(), loadout);
            return 0;
        }).ConfigureAwait(false);
    }

    [Verb("loadout reindex", nameof(UiText.CliVerbLoadoutReindex))]
    private static async Task<int> Reindex([Injected] IRenderer renderer,
        [Option("l", "loadout", nameof(UiText.CliOptionModProfile))] Loadout.ReadOnly loadout,
        [Injected] CancellationToken token)
    {
        loadout = loadout.Db.Connection.Db.RequireWritableProfile(loadout.LoadoutId);
        await renderer.Text("Reindexing {0}", loadout.Name);
        var synchronizer = loadout.InstallationInstance.GetGame().Synchronizer;
        await synchronizer.ReindexState(loadout.InstallationInstance);
        return 0;
    }

    [Verb("loadouts list", nameof(UiText.CliVerbLoadoutsList))]
    private static async Task<int> ListLoadouts([Injected] IRenderer renderer,
        [Injected] IConnection conn,
        [Injected] CancellationToken token)
    {
        var db = conn.Db;
        await Loadout.All(db)
            .Where(x => x.IsVisible() && db.CanEditProfile(x.LoadoutId))
            .Select(list => (list.LoadoutId, list.Name, list.Installation.Name, list.GameVersion, list.Installation.Store, LoadoutItem.FindByLoadout(db, list.Id)))
            .RenderTable(renderer, "Id", "Name", "Game", "Version", "Store", "Items").ConfigureAwait(false);
        return 0;
    }

    [Verb("loadout group list", nameof(UiText.CliVerbLoadoutGroupList))]
    private static async Task<int> ListGroupContents([Injected] IRenderer renderer,
        [Option("l", "loadout", nameof(UiText.CliOptionLoad))] Loadout.ReadOnly loadout,
        [Option("g", "group", nameof(UiText.CliOptionGroup))] string groupName,
        [Option("f", "filterFiles", nameof(UiText.CliOptionFilter), true)] Matcher? filterFiles,
        [Injected] CancellationToken token)
    {
        var mod = LoadoutItem.FindByLoadout(loadout.Db, loadout)
            .OfTypeLoadoutItemGroup()
            .First(m => m.AsLoadoutItem().Name == groupName);

        if (!mod.IsValid())
            return await renderer.InputError("Group {0} not found", groupName);

        Func<string, bool> filter = _ => true;

        if (filterFiles != null)
            filter = s => filterFiles.Match(s).HasMatches;

        await mod.Children
            .Select(c =>
                {
                    var hasPath = c.TryGetAsLoadoutItemWithTargetPath(out var withPath);
                    var hasFile = withPath.TryGetAsLoadoutFile(out var withFile);

                    if (hasPath && hasFile)
                        return (withPath.TargetPath.Item2, withPath.TargetPath.Item3, withFile.Hash.ToString());

                    if (hasPath)
                        return (withPath.TargetPath.Item2, withPath.TargetPath.Item3, "<none>");

                    return default((LocationId, RelativePath, string));

                })
            .Where(v => v != default((LocationId, RelativePath, string)))
            .Where(f => filter(f.Item2.ToString()))
            .OrderBy(v => v.Item1)
            .ThenBy(v => v.Item2)
            .RenderTable(renderer, "Folder", "File", "Hash");
        return 0;
    }

    [Verb("loadout group items delete", nameof(UiText.CliVerbLoadoutGroupItemsDelete))]
    private static async Task<int> DeleteGroupItems(
        [Injected] IRenderer renderer,
        [Option("l", "loadout", nameof(UiText.CliOptionLoad))] Loadout.ReadOnly loadout,
        [Option("g", "group", nameof(UiText.CliOptionGroup))] string groupName,
        [Option("f", "filterFiles", nameof(UiText.CliOptionFilter))] Matcher filterFiles,
        [Injected] CancellationToken token)
    {
        loadout = loadout.Db.Connection.Db.RequireWritableProfile(loadout.LoadoutId);
        var mod = LoadoutItem.FindByLoadout(loadout.Db, loadout)
            .OfTypeLoadoutItemGroup()
            .First(m => m.AsLoadoutItem().Name == groupName);

        if (!mod.IsValid())
            return await renderer.InputError("Group {0} not found", groupName);

        var ids = mod.Children
            .OfTypeLoadoutItemWithTargetPath()
            .Where(t => filterFiles.Match(t.TargetPath.Item3.ToString()).HasMatches)
            .Select(f => f.Id)
            .ToArray();

        await renderer.Text("Deleting {0} items", ids.Length);

        using var tx = loadout.Db.Connection.BeginTransaction();
        tx.ProtectProfile(loadout.Db, loadout.LoadoutId);
        tx.ProtectItem(loadout.Db, mod.Id, loadout.LoadoutId);
        foreach (var id in ids)
        {
            tx.ProtectItem(loadout.Db, id, loadout.LoadoutId);
            tx.Delete(id, false);
        }
        await tx.Commit();

        await renderer.Text("Complete", ids.Length);

        return 0;
    }

    [Verb("loadout groups list", nameof(UiText.CliVerbLoadoutGroupsList))]
    private static async Task<int> ListGroups([Injected] IRenderer renderer,
        [Option("l", "loadout", nameof(UiText.CliOptionLoad))] Loadout.ReadOnly loadout,
        [Injected] CancellationToken token)
    {
        await LoadoutItem.FindByLoadout(loadout.Db, loadout)
            .OfTypeLoadoutItemGroup()
            .Select(mod => (mod.AsLoadoutItem().Name, mod.Children.Count))
            .RenderTable(renderer, "Name", "Items");

        return 0;
    }

    [Verb("loadout revisions", nameof(UiText.CliVerbLoadoutRevisions))]
    private static async Task<int> ListRevisions([Injected] IRenderer renderer,
        [Option("l", "loadout", nameof(UiText.CliOptionLoad))] Loadout.ReadOnly loadout,
        [Injected] IConnection connection,
        [Injected] UndoService undoService,
        [Injected] CancellationToken token)
    {
        var revisions = undoService.RevisionsFor(loadout);

        await revisions.OrderBy(r => r.Revision.Timestamp)
            .Select((r, idx) => (idx, r.Revision.Timestamp, r.Revision.TxEntity, r.ModCount))
            .RenderTable(renderer, "Rev #", "Timestamp", "Tx", "ModCount");

        return 0;
    }

    [Verb("loadout revert", nameof(UiText.CliVerbLoadoutRevert))]
    private static async Task<int> Revert([Injected] IRenderer renderer,
        [Option("l", "loadout", nameof(UiText.CliOptionLoad))] Loadout.ReadOnly loadout,
        [Option("r", "revisionNumber", nameof(UiText.CliOptionRevisionNumber))] int revisionNumber,
        [Injected] IConnection connection,
        [Injected] UndoService undoService,
        [Injected] CancellationToken token)
    {

        loadout = loadout.Db.Connection.Db.RequireWritableProfile(loadout.LoadoutId);
        var revisions = undoService.RevisionsFor(loadout);

        var revision = revisions.OrderBy(r => r.Revision.Timestamp)
            .Select((r, idx) => (Idx: idx, r.Revision))
            .FirstOrDefault(row => row.Idx == revisionNumber);

        await undoService.RevertTo(revision.Revision);

        return 0;
    }
}
