using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Sdk.Localization;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;

namespace NexusMods.Features.Updates;

internal sealed partial class VersionCatalog
{
    private readonly SemaphoreSlim _batch = new(1, 1);

    internal static HashSet<EntityId?> InstalledTargets(IEnumerable<ModChoice> choices) =>
        UpdatePlan.InstalledTargets(choices);

    internal static ModChoice[] Plan(IEnumerable<ModChoice> requested, IEnumerable<ModChoice> catalog) =>
        UpdatePlan.Expand(requested, catalog);

    public async Task<UpdateResult> UpdateBatchAsync(IReadOnlyList<ModChoice> confirmed,
        bool removeOld, bool checkpoints, CancellationToken token,
        Func<NexusModsFileMetadata.ReadOnly, int, int, CancellationToken, Task<ModRelease>>? download = null,
        Action? preparing = null, BatchOptions? options = null)
    {
        if (!await _batch.WaitAsync(0, token).ConfigureAwait(false)) throw new InvalidOperationException("Update already in progress");
        try
        {
            var plan = confirmed.ToArray();
            if (plan.Length == 0 || plan.Any(c => !c.HasUpdate) ||
                plan.DistinctBy(c => c.File.Id).Count() != plan.Length ||
                plan.Select(c => c.File.Scope).Distinct().Count() != 1 ||
                plan.SelectMany(c => c.Installations.Select(i => (i.Profile, i.Parent, c.Target)))
                    .GroupBy(x => x).Any(group => group.Count() > 1))
                throw new InvalidOperationException("Stale or duplicate update selection");

            var initial = connection.Db;
            foreach (var choice in plan)
            {
                initial.RequireWritableArchive(choice.File.Id);
                if (choice.Next is { } next) initial.RequireWritableArchive(next.Id);
            }
            if (Related(Relations(initial), plan).Any(link => !CanChangeRelation(initial, link)))
                throw new InvalidOperationException(UiText.GameChangesUnavailable);
            if (plan.Any(c => Rule(initial, c.File.Id).Pinned))
                throw new SelectionChangedException();
            if (options != null)
            {
                var fresh = await Task.Run(() => ReadAsync(options.Profile, token), token).ConfigureAwait(false);
                ValidatePlan(plan, options.Rules, fresh);
            }
            var pending = await StartQueueAsync(plan, removeOld, checkpoints, options, token).ConfigureAwait(false);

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
                var file = await download(remote, index + 1, needed.Length, token).ConfigureAwait(false);
                if (file.MetadataId != remote.Id) throw new InvalidDataException("Unexpected download");
                downloads.Add(remote.Id, file);
            }

            token.ThrowIfCancellationRequested();
            preparing?.Invoke();
            if (pending != null) RequirePending(pending);
            // Installer jobs may use the dispatcher for interaction. Do not block the UI thread.
            var result = await Task.Run(() => CommitUpdatesAsync(plan, downloads, removeOld, checkpoints, options, pending, token), token).ConfigureAwait(false);
            if (pending != null) Transfers.Remove(pending);
            return result;
        }
        finally
        {
            _downloading = null;
            _batch.Release();
        }
    }

    private async Task<UpdateResult> CommitUpdatesAsync(ModChoice[] plan, Dictionary<EntityId, ModRelease> downloads,
        bool removeOld, bool checkpoints, BatchOptions? options, PendingBatch? pending, CancellationToken token)
    {
        var db = connection.Db;
        if (options != null)
        {
            var fresh = await ReadAsync(db, options.Profile, token).ConfigureAwait(false);
            var resolved = plan.Select(choice => choice.Next == null && choice.Download is { } remote
                ? choice with { Next = downloads[remote.Id] with { Scope = choice.File.Scope } }
                : choice).ToArray();
            ValidatePlan(resolved, options.Rules, fresh);
        }

        var (changes, completed) = await PrepareReplacementsAsync(db, plan, downloads, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (options != null && !Related(options.Rules, plan).SequenceEqual(Related(Relations(db), plan)))
            throw new SelectionChangedException();
        var reserved = removeOld && !checkpoints && options?.Retain == true
            ? completed.Where(c => c.CanReleaseAfterUpdate && c.Installations.Any()).ToArray() : [];
        var receipt = Receipt(db, completed, reserved.Length > 0 ? DateTimeOffset.UtcNow.AddDays(7) : null);
        void Stage(ITransaction tx)
        {
            if (pending != null) RequirePending(pending);
            StageReceipt(tx, db, receipt, reserved, pending);
        }
        if (changes.Count != 0)
        {
            var context = new ReplacementOptions(receipt.Id.ToString(), options?.RepeatChoices ?? true, StageRecords: Stage);
            await services.GetRequiredService<ILoadoutManager>().ReplaceBatch(changes, checkpoints, token, db, context).ConfigureAwait(false);
        }
        else
        {
            using var tx = connection.BeginTransaction();
            Stage(tx);
            token.ThrowIfCancellationRequested();
            await tx.Commit().ConfigureAwait(false);
        }

        var (removed, cleanupFailed) = removeOld
            ? await CleanupAfterCommitAsync(completed, reserved, checkpoints).ConfigureAwait(false) : (0, false);
        return new UpdateResult(completed[0].Next!, completed.DistinctBy(c => c.Next!.Id).Count(),
            changes.Select(c => c.Profile).Distinct().Count(), changes.Count, removed + reserved.Length, cleanupFailed, reserved.Length);
    }

    private async Task<(List<LoadoutReplacement> Changes, List<ModChoice> Completed)> PrepareReplacementsAsync(
        IDb db, ModChoice[] plan, Dictionary<EntityId, ModRelease> downloads, CancellationToken token)
    {
        var missing = UnavailableItems(db, token);
        var changes = new List<LoadoutReplacement>();
        var completed = new List<ModChoice>();
        var seen = new Dictionary<LibraryItemId, ModRelease>();
        foreach (var choice in plan)
        {
            token.ThrowIfCancellationRequested();
            var confirmed = choice.Next ?? downloads[choice.Download!.Value.Id];
            if (missing.Contains(choice.File.Id.Value) || missing.Contains(confirmed.Id.Value))
                throw new SelectionChangedException();
            var old = await RecheckAsync(choice.File).ConfigureAwait(false);
            var next = await RecheckAsync(confirmed).ConfigureAwait(false);
            if (old.IsReadOnly || next.IsReadOnly || next.Withdrawn) throw new SelectionChangedException();
            if (old.Pinned || !HasProvider(db, old.Id) || !HasProvider(db, next.Id))
                throw new InvalidOperationException("Pinned or unavailable archive");
            if (old.Id == next.Id) throw new InvalidDataException("Cannot install an identical archive");
            if (choice.Download is { } remote)
            {
                var latest = NexusModsFileMetadata.Load(db, remote.Id);
                if (!latest.IsValid() || latest.Uid != remote.Uid || !string.Equals(latest.Version, remote.Version, StringComparison.Ordinal) ||
                    next.MetadataId != remote.Id || !UpdatePlan.UsableDownload(old, latest))
                    throw new InvalidDataException("Update no longer matches its Nexus file");
            }
            else if (!next.IsUpgradeOf(old))
                throw new InvalidDataException("Archive is not an upgrade");

            var current = new ModChoice(old, next, null);
            if (!old.Uses.ToHashSet().SetEquals(choice.File.Uses) ||
                !current.Installations.ToHashSet().SetEquals(choice.Installations))
                throw new SelectionChangedException();
            changes.AddRange(current.Installations.Select(i => new LoadoutReplacement(i.Profile, i.Group, old.Id, next.Id)));
            completed.Add(current);
        }
        return (changes, completed);

        async Task<ModRelease> RecheckAsync(ModRelease confirmed)
        {
            if (seen.TryGetValue(confirmed.Id, out var known)) return known;
            var file = LibraryFile.Load(db, confirmed.Id);
            if (!file.IsValid()) throw new InvalidOperationException("Missing archive");
            var latest = RecheckLink(db, await DescribeAsync(db, file, token).ConfigureAwait(false), confirmed) with { Scope = confirmed.Scope };
            if (latest.MetadataId != confirmed.MetadataId || latest.PageId != confirmed.PageId ||
                !string.Equals(latest.Info.Version, confirmed.Info.Version, StringComparison.Ordinal) || latest.Bytes != confirmed.Bytes ||
                latest.ManualMetadata != confirmed.ManualMetadata || latest.Pinned != confirmed.Pinned)
                throw new SelectionChangedException();
            seen.Add(confirmed.Id, latest);
            return latest;
        }
    }

    private async Task<(int Removed, bool Failed)> CleanupAfterCommitAsync(List<ModChoice> completed,
        ModChoice[] reserved, bool checkpoints)
    {
        // Never roll back or retry a committed installation because cleanup failed.
        try
        {
            var eligible = completed.Except(reserved).Where(c => c.CanReleaseAfterUpdate &&
                (!checkpoints || !c.Installations.Any())).ToArray();
            if (eligible.Length == 0) return (0, false);
            var removed = await RemoveOldAsync(eligible, CancellationToken.None).ConfigureAwait(false);
            return (removed, removed != eligible.Length);
        }
        catch (Exception e) when (IsCleanupFailure(e))
        {
            LogCleanupFailure(services.GetRequiredService<ILogger<VersionCatalog>>(), e);
            return (0, true);
        }
    }
}
