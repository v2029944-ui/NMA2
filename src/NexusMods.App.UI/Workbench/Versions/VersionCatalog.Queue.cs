using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.App.UI.Workbench;

internal sealed record BatchOptions(LoadoutId? Profile, bool Retain, bool RepeatChoices,
    ModRelation[] Rules, Guid? Resume = null);

internal sealed record PendingItem(ulong Source, string Name, string From, string To,
    ulong? Local, ulong? Remote, InstallSite[] Sites)
{
    internal static PendingItem Create(ModChoice row) => new(row.File.Key, row.File.Info.Name,
        row.File.Info.Version, row.NextVersion ?? "", row.Next?.Key, row.Download?.Id.Value,
        row.Installations.Select(InstallSite.From).OrderBy(x => x.Group).ToArray());

    internal bool Matches(ModChoice row) => row.File.Key == Source && row.File.Info.Version == From &&
        !row.File.Pinned && To == row.NextVersion &&
        (Local.HasValue ? Local == row.Next?.Key : Remote.HasValue && Remote == (row.Download?.Id ?? row.Next?.MetadataId)?.Value) &&
        Sites.SequenceEqual(row.Installations.Select(InstallSite.From).OrderBy(x => x.Group));
}

internal sealed record PendingBatch(Guid Id, DateTimeOffset Started, ulong? Account, ulong? Profile,
    PendingItem[] Items, bool Remove, bool Snapshot, bool Retain, bool RepeatChoices, ModRelation[] Rules)
{
    internal bool Matches(IReadOnlyList<ModChoice> plan)
    {
        if (Items.Length != plan.Count) return false;
        var byFile = plan.ToDictionary(row => row.File.Key);
        return Items.All(item => byFile.TryGetValue(item.Source, out var row) && item.Matches(row));
    }

    public string Key => UpdateRecords.Pending + Id;
    public LoadoutId? SelectedProfile() => Profile.HasValue ? LoadoutId.From(EntityId.From(Profile.Value)) : null;
}

internal sealed partial class VersionCatalog
{
    private PendingBatch? _downloading;

    private string PartName(Guid batch, ulong file) => _fs.GetKnownPath(NmaPaths.SelectBase(KnownPath.LocalApplicationDataDirectory))
        .Combine($"NMA2/Transfers/{batch:N}-{file}.part").ToString();

    private AbsolutePath TransferPath(PendingBatch batch, EntityId file)
    {
        if (!batch.Items.Any(x => x.Remote == file.Value)) throw new InvalidOperationException("File outside the confirmed queue");
        var name = PartName(batch.Id, file.Value);
        Directory.CreateDirectory(Path.GetDirectoryName(name)!);
        return _fs.FromUnsanitizedFullPath(name);
    }

    private void RemoveParts(PendingBatch batch)
    {
        foreach (var item in batch.Items.Where(i => i.Remote.HasValue))
        {
            try
            {
                var part = PartName(batch.Id, item.Remote!.Value);
                File.Delete(part + ".resume");
                File.Delete(part);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    internal PendingBatch[] Pending() => UpdateRecords.All<PendingBatch>(_conn.Db, UpdateRecords.Pending)
        .OrderByDescending(x => x.Started).ToArray();

    internal int ReadyCount(PendingBatch batch)
    {
        var db = _conn.Db;
        return batch.Items.Where(item => item.Remote.HasValue).DistinctBy(x => x.Remote)
            .Count(x => NexusModsLibraryItem.FindByFileMetadata(db, EntityId.From(x.Remote!.Value)).Any());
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
            !Loadout.Load(_conn.Db, pending.SelectedProfile()!.Value).IsValid())
            throw new InvalidOperationException("Queue profile no longer exists");
    }

    internal async Task<ModChoice[]> ResumePlanAsync(PendingBatch pending, CancellationToken token)
    {
        var db = _conn.Db;
        if (UpdateRecords.Read<PendingBatch>(db, pending.Key) is not { } saved || saved.Started != pending.Started)
            throw new InvalidOperationException("Queue no longer available");
        RequirePending(saved);
        var rows = await ReadAsync(saved.SelectedProfile(), token);
        var selected = new List<ModChoice>();
        foreach (var item in saved.Items)
        {
            var current = rows.SingleOrDefault(c => c.File.Key == item.Source);
            if (current == null || !item.Matches(current)) throw new InvalidOperationException("Queue no longer matches the catalog");
            if (item.Remote.HasValue && current.Next != null)
                current = current with { Download = NexusModsFileMetadata.Load(_conn.Db, EntityId.From(item.Remote.Value)) };
            if (!current.HasUpdate) throw new InvalidOperationException("Update no longer available");
            selected.Add(current);
        }
        ValidatePlan(selected, saved.Rules, rows);
        return selected.ToArray();
    }

    private void ValidatePlan(IReadOnlyList<ModChoice> plan, ModRelation[] rules, IEnumerable<ModChoice> catalog)
    {
        var active = Relations();
        if (!Related(rules, plan).SequenceEqual(Related(active, plan)) ||
            !Review(plan, catalog, active).Choices.Select(c => c.File.Key).ToHashSet()
                .SetEquals(plan.Select(c => c.File.Key)))
            throw new InvalidOperationException("Update rules changed");
    }

    internal async Task DiscardAsync(Guid id)
    {
        await _batch.WaitAsync();
        try
        {
            var db = _conn.Db;
            var key = UpdateRecords.Pending + id;
            var batch = UpdateRecords.Read<PendingBatch>(db, key);
            if (batch == null) return;
            using var tx = _conn.BeginTransaction();
            UpdateRecords.RequireUnchanged(tx, db, key);
            UpdateRecords.Remove(tx, db, key);
            await tx.Commit();
            RemoveParts(batch);
        }
        finally { _batch.Release(); }
    }

    private async Task<PendingBatch?> StartQueueAsync(ModChoice[] plan, bool remove, bool snapshot, BatchOptions? options,
        CancellationToken token)
    {
        if (options == null) return null;
        var db = _conn.Db;
        var profile = options.Profile?.Value.Value;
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
        using var tx = _conn.BeginTransaction();
        foreach (var previous in replaced)
        {
            UpdateRecords.RequireUnchanged(tx, db, previous.Key);
            UpdateRecords.Remove(tx, db, previous.Key);
        }
        UpdateRecords.Save(tx, db, batch.Key, batch);
        token.ThrowIfCancellationRequested();
        await tx.Commit();
        foreach (var previous in replaced) RemoveParts(previous);
        return batch;
    }
}
