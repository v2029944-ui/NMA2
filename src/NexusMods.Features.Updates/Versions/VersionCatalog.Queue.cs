using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

internal sealed partial class VersionCatalog
{
    private PendingBatch? _downloading;

    private TransferFiles Transfers => new(_fs.GetKnownPath(NmaPaths.SelectBase(KnownPath.LocalApplicationDataDirectory))
        .Combine("NMA2/Transfers"));

    public PendingBatch[] Pending() => UpdateRecords.All<PendingBatch>(connection.Db, UpdateRecords.Pending)
        .OrderByDescending(x => x.Started).ToArray();

    public int ReadyCount(PendingBatch batch)
    {
        var db = connection.Db;
        return batch.Items.Where(item => item.Remote.HasValue).DistinctBy(x => x.Remote)
            .Count(x => NexusModsLibraryItem.FindByFileMetadata(db, EntityId.From(x.Remote!.Value)).Count > 0);
    }

    private static ModRelation[] Related(IEnumerable<ModRelation> rules, IEnumerable<ModChoice> plan)
    {
        var files = plan.Select(c => c.File.Key).ToHashSet();
        return rules.Where(r => files.Contains(r.Primary) || files.Contains(r.Partner)).OrderBy(r => r.Id).ToArray();
    }

    private void RequirePending(PendingBatch pending)
    {
        if (pending.Account.HasValue && pending.Account != _login.UserInfo?.UserId.Value)
            throw new UnauthorizedAccessException("This queue belongs to another account");
        if (pending.Profile.HasValue &&
            !Loadout.Load(connection.Db, pending.SelectedProfile()!.Value).IsValid())
            throw new InvalidOperationException("Queue profile no longer exists");
    }

    public async Task<ModChoice[]> ResumePlanAsync(PendingBatch pending, CancellationToken token)
    {
        var db = connection.Db;
        if (UpdateRecords.Read<PendingBatch>(db, pending.Key) is not { } saved || saved.Started != pending.Started)
            throw new InvalidOperationException("Queue no longer available");
        RequirePending(saved);
        var rows = await ReadAsync(saved.SelectedProfile(), token).ConfigureAwait(false);
        var selected = new List<ModChoice>();
        foreach (var item in saved.Items)
        {
            var current = rows.SingleOrDefault(c => c.File.Key == item.Source);
            if (current == null || !item.Matches(current)) throw new InvalidOperationException("Queue no longer matches the catalog");
            if (item.Remote.HasValue && current.Next != null)
                current = current with { Download = NexusModsFileMetadata.Load(connection.Db, EntityId.From(item.Remote.Value)) };
            if (!current.HasUpdate) throw new InvalidOperationException("Update no longer available");
            selected.Add(current);
        }
        ValidatePlan(selected, saved.Rules, rows);
        return selected.ToArray();
    }

    private void ValidatePlan(IReadOnlyList<ModChoice> plan, IReadOnlyList<ModRelation> rules, IEnumerable<ModChoice> catalog)
    {
        var active = Relations();
        if (!Related(rules, plan).SequenceEqual(Related(active, plan))) throw new SelectionChangedException();
        var sourceIds = plan.Select(x => x.File.Id).ToHashSet();
        var rows = catalog.ToArray();
        var downloaded = plan.Where(x => x.Next != null && x.Download.HasValue).ToDictionary(x => x.File.Id);
        var refreshed = rows.Where(row => sourceIds.Contains(row.File.Id)).Select(row =>
        {
            // Once a download is indexed it becomes a local version, even for library-only rows.
            if (!downloaded.TryGetValue(row.File.Id, out var expected) || row.Download.HasValue ||
                row.Next?.Id != expected.Next!.Id || row.Next.MetadataId != expected.Download!.Value.Id)
                return row;
            return row with { Download = expected.Download };
        });
        RequireSameChoices(plan, Review(refreshed, rows, active).Choices);
    }

    public async Task DiscardAsync(Guid id)
    {
        await _batch.WaitAsync().ConfigureAwait(false);
        try
        {
            var db = connection.Db;
            var key = UpdateRecords.Pending + id;
            var batch = UpdateRecords.Read<PendingBatch>(db, key);
            if (batch == null) return;
            using var tx = connection.BeginTransaction();
            UpdateRecords.RequireUnchanged(tx, db, key);
            UpdateRecords.Remove(tx, db, key);
            await tx.Commit().ConfigureAwait(false);
            Transfers.Remove(batch);
        }
        finally { _batch.Release(); }
    }

    private async Task<PendingBatch?> StartQueueAsync(ModChoice[] plan, bool remove, bool snapshot, BatchOptions? options,
        CancellationToken token)
    {
        if (options == null) return null;
        var db = connection.Db;
        var profile = options.Profile?.Value.Value;
        if (options.Profile is { } target) db.RequireWritableProfile(target);
        if (options.Resume.HasValue)
        {
            var pending = UpdateRecords.Read<PendingBatch>(db, UpdateRecords.Pending + options.Resume.Value)
                ?? throw new InvalidOperationException("Pending batch missing");
            RequirePending(pending);
            if (pending.Profile != profile || !pending.Matches(plan))
                throw new InvalidOperationException("Pending batch differs from confirmation");
            return pending;
        }

        // The normal Update button can retry a paused batch too, even if all
        // downloads finished before the installer was cancelled. Keep its part files.
        var account = _login.UserInfo?.UserId.Value;
        var sources = plan.Select(c => c.File.Key).ToHashSet();
        var replaced = Pending().Where(x => x.Profile == profile && x.Account == account &&
            sources.SetEquals(x.Items.Select(item => item.Source))).ToArray();
        var existing = replaced.FirstOrDefault(x => x.Matches(plan));
        if (existing != null) return existing;
        if (plan.All(x => x.Next != null)) return null;

        var batch = new PendingBatch(Guid.NewGuid(), DateTimeOffset.UtcNow, account,
            profile, plan.Select(PendingItem.Create).ToArray(), remove, snapshot, options.Retain,
            options.RepeatChoices, Related(options.Rules, plan));
        using var tx = connection.BeginTransaction();
        if (options.Profile is { } owner) tx.ProtectProfile(db, owner);
        foreach (var choice in plan)
        {
            tx.ProtectArchive(db, choice.File.Id);
            if (choice.Next is { } next) tx.ProtectArchive(db, next.Id);
        }
        foreach (var previous in replaced)
        {
            UpdateRecords.RequireUnchanged(tx, db, previous.Key);
            UpdateRecords.Remove(tx, db, previous.Key);
        }
        UpdateRecords.Save(tx, db, batch.Key, batch);
        token.ThrowIfCancellationRequested();
        await tx.Commit().ConfigureAwait(false);
        foreach (var previous in replaced) Transfers.Remove(previous);
        return batch;
    }
}
