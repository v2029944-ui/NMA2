using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;

namespace NexusMods.App.UI.Workbench;

internal sealed record UpdateResult(ModRelease First, int Targets, int Profiles, int Installations,
    int Removed, bool CleanupFailed, int Reserved = 0);

internal sealed partial class VersionCatalog
{
    private readonly SemaphoreSlim _batch = new(1, 1);

    internal static HashSet<EntityId?> InstalledTargets(IEnumerable<ModChoice> choices) =>
        choices.Where(c => c.HasUpdate && c.Installations.Any()).Select(c => c.Target).ToHashSet();

    // A row represents an archive. Several rows may point to the same destination archive.
    // Expanding by exact destination also covers profiles still on older releases of that variant.
    internal static ModChoice[] Plan(IEnumerable<ModChoice> requested, IEnumerable<ModChoice> catalog)
    {
        var selected = requested.Where(x => x.HasUpdate).DistinctBy(x => x.File.Id).ToArray();
        var targets = InstalledTargets(selected);
        return selected.Concat(catalog.Where(x => x.HasUpdate && targets.Contains(x.Target) && x.Installations.Any()))
            .DistinctBy(x => x.File.Id).ToArray();
    }

    internal async Task<UpdateResult> UpdateBatchAsync(IReadOnlyList<ModChoice> confirmed,
        bool removeOld, bool checkpoints, CancellationToken token,
        Func<NexusModsFileMetadata.ReadOnly, int, int, CancellationToken, Task<ModRelease>>? download = null,
        Action? preparing = null, BatchOptions? options = null)
    {
        if (!await _batch.WaitAsync(0, token)) throw new InvalidOperationException("Update already in progress");
        try
        {
            var plan = confirmed.ToArray();
            if (plan.Length == 0 || plan.Any(c => !c.HasUpdate) ||
                plan.DistinctBy(c => c.File.Id).Count() != plan.Length ||
                plan.Select(c => c.File.Scope).Distinct().Count() != 1 ||
                plan.SelectMany(c => c.Installations.Select(i => (i.Profile, i.Parent, c.Target)))
                    .GroupBy(x => x).Any(group => group.Count() > 1))
                throw new InvalidOperationException("Stale or duplicate update selection");

            if (plan.Any(c => Rule(_conn.Db, c.File.Id).Pinned))
                throw new InvalidOperationException("Pinned version");
            if (options != null)
                ValidatePlan(plan, options.Rules, await ReadAsync(options.Profile, token));
            var pending = await StartQueueAsync(plan, removeOld, checkpoints, options, token);

            _downloading = pending;
            // Do not start any installer until every distinct download is available.
            var needed = plan.Where(c => c.Next == null).Select(c => c.Download!.Value).DistinctBy(x => x.Id).ToArray();
            var downloads = new Dictionary<EntityId, ModRelease>();
            for (var index = 0; index < needed.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                if (pending != null) RequirePending(pending);
                var remote = needed[index];
                if (download == null) throw new InvalidOperationException("Missing download service");
                var file = await download(remote, index + 1, needed.Length, token);
                if (file.MetadataId != remote.Id) throw new InvalidDataException("Unexpected download");
                downloads.Add(remote.Id, file);
            }

            token.ThrowIfCancellationRequested();
            preparing?.Invoke();
            if (pending != null) RequirePending(pending);
            // Installer jobs may use the dispatcher for interaction. Do not block the UI thread.
            var result = await Task.Run(() => CommitUpdates(plan, downloads, removeOld, checkpoints, options, pending, token), token);
            if (pending != null) RemoveParts(pending);
            return result;
        }
        finally
        {
            _downloading = null;
            _batch.Release();
        }
    }

    private async Task<UpdateResult> CommitUpdates(ModChoice[] plan, Dictionary<EntityId, ModRelease> downloads,
        bool removeOld, bool checkpoints, BatchOptions? options, PendingBatch? pending, CancellationToken token)
    {
        var db = _conn.Db;
        var changes = new List<LoadoutReplacement>();
        var completed = new List<ModChoice>();
        var seen = new Dictionary<LibraryItemId, ModRelease>();
        foreach (var choice in plan)
        {
            token.ThrowIfCancellationRequested();
            var confirmed = choice.Next ?? downloads[choice.Download!.Value.Id];
            var old = await Recheck(choice.File);
            var next = await Recheck(confirmed);
            if (old.Pinned || !HasProvider(db, old.Id) || !HasProvider(db, next.Id))
                throw new InvalidOperationException("Pinned or unavailable archive");
            if (old.Id == next.Id) throw new InvalidDataException("Cannot install an identical archive");
            if (choice.Download is { } remote)
            {
                var latest = NexusModsFileMetadata.Load(db, remote.Id);
                if (!latest.IsValid() || latest.Uid != remote.Uid || latest.Version != remote.Version ||
                    next.MetadataId != remote.Id || !UsableDownload(old, latest))
                    throw new InvalidDataException("Update no longer matches its Nexus file");
            }
            else if (!next.IsUpgradeOf(old))
                throw new InvalidDataException("Archive is not an upgrade");

            var current = new ModChoice(old, next, null);
            if (!old.Uses.ToHashSet().SetEquals(choice.File.Uses) ||
                !current.Installations.ToHashSet().SetEquals(choice.Installations))
                throw new InvalidOperationException("Installations changed during preparation");
            changes.AddRange(current.Installations.Select(i => new LoadoutReplacement(i.Profile, i.Group, old.Id, next.Id)));
            completed.Add(current);
        }

        token.ThrowIfCancellationRequested();
        if (options != null && !Related(options.Rules, plan).SequenceEqual(Related(Relations(db), plan)))
            throw new InvalidOperationException("Update rules changed");
        var reserved = removeOld && !checkpoints && options?.Retain == true
            ? completed.Where(c => c.CanReleaseAfterUpdate && c.Installations.Any()).ToArray() : [];
        var receipt = Receipt(db, completed, reserved.Length > 0 ? DateTimeOffset.UtcNow.AddDays(7) : null);
        void Stage(ITransaction tx) => StageReceipt(tx, db, receipt, reserved, pending);
        if (changes.Count != 0)
        {
            var context = new ReplacementOptions(receipt.Id.ToString(), options?.RepeatChoices ?? true, StageRecords: Stage);
            await services.GetRequiredService<ILoadoutManager>().ReplaceBatch(changes, checkpoints, token, db, context);
        }
        else
        {
            using var tx = _conn.BeginTransaction();
            Stage(tx);
            token.ThrowIfCancellationRequested();
            await tx.Commit();
        }

        // Permanent cleanup happens after the profile transaction.
        var removed = reserved.Length;
        var cleanupFailed = false;
        if (removeOld)
        {
            try
            {
                var eligible = completed.Except(reserved).Where(c => c.CanReleaseAfterUpdate &&
                    (!checkpoints || !c.Installations.Any())).ToArray();
                if (eligible.Length != 0)
                    removed += await RemoveOldAsync(eligible, CancellationToken.None);
            }
            catch (Exception e)
            {
                cleanupFailed = true;
                services.GetRequiredService<ILogger<VersionCatalog>>().LogWarning(e,
                    "Profiles updated. Old library entries retained after a cleanup error");
            }
        }

        return new UpdateResult(completed[0].Next!, completed.DistinctBy(c => c.Next!.Id).Count(),
            changes.Select(c => c.Profile).Distinct().Count(), changes.Count, removed, cleanupFailed, reserved.Length);

        async Task<ModRelease> Recheck(ModRelease confirmed)
        {
            if (seen.TryGetValue(confirmed.Id, out var known)) return known;
            var file = LibraryFile.Load(db, confirmed.Id);
            if (!file.IsValid()) throw new InvalidOperationException("Missing archive");
            var latest = RecheckLink(db, await Describe(db, file, token), confirmed) with { Scope = confirmed.Scope };
            if (latest.MetadataId != confirmed.MetadataId || latest.PageId != confirmed.PageId ||
                latest.Info.Version != confirmed.Info.Version || latest.Bytes != confirmed.Bytes ||
                latest.ManualMetadata != confirmed.ManualMetadata || latest.Pinned != confirmed.Pinned)
                throw new InvalidOperationException("Archive metadata changed during preparation");
            seen.Add(confirmed.Id, latest);
            return latest;
        }
    }
}
