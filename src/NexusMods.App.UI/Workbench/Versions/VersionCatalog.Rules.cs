using NexusMods.Abstractions.Loadouts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.Networking.ModUpdates;

namespace NexusMods.App.UI.Workbench;

internal enum RelationKind { Translation, Dependency, Companion }
internal enum FollowRule { Together, Wait, Notify }

internal sealed record ModRelation(Guid Id, ulong Primary, ulong Partner, string PrimaryName, string PartnerName,
    RelationKind Kind, FollowRule Mode, string Minimum)
{
    public string Key => UpdateRecords.Relations + Id;

    internal ModRelation Advance(VersionChange[] changes)
    {
        ulong Next(ulong file) => changes.FirstOrDefault(c => c.From == file && c.Sites.Length > 0)?.To ?? file;
        return this with { Primary = Next(Primary), Partner = Next(Partner) };
    }

    public string Label => Kind switch
    {
        RelationKind.Translation => UiText.RTranslation,
        RelationKind.Dependency => UiText.RDependency,
        _ => UiText.RCompanion,
    };

    public string RuleText => Mode switch
    {
        FollowRule.Together => UiText.RTogether,
        FollowRule.Wait => UiText.RWait,
        _ => UiText.RNotify,
    };
}

internal sealed record BatchReview(ModChoice[] Choices, string[] Notes, ModRelation[] Rules);

internal sealed partial class VersionCatalog
{
    internal static FileRule Rule(IDb db, LibraryItemId id) =>
        UpdateRecords.Read<FileRule>(db, UpdateRecords.FileKey(id)) ?? new FileRule();

    internal static ModRelation[] Relations(IDb db) => UpdateRecords.All<ModRelation>(db, UpdateRecords.Relations).ToArray();
    internal ModRelation[] Relations() => Relations(_conn.Db);

    public Task PinAsync(ModRelease file, bool pinned) => SetFileRuleAsync(file,
        rule => rule with { Pinned = pinned });

    private async Task SetFileRuleAsync(ModRelease file, Func<FileRule, FileRule> change)
    {
        await _batch.WaitAsync();
        try
        {
            var db = _conn.Db;
            if (!HasProvider(db, file.Id)) throw new InvalidOperationException("Missing archive");
            var current = Rule(db, file.Id);
            if (file.Pinned != current.Pinned || file.ManualMetadata != current.Metadata)
                throw new InvalidOperationException("Stale file details");
            var next = change(current);
            using var tx = _conn.BeginTransaction();
            var key = UpdateRecords.FileKey(file.Id);
            UpdateRecords.RequireUnchanged(tx, db, key);
            if (next == new FileRule()) UpdateRecords.Remove(tx, db, key);
            else UpdateRecords.Save(tx, db, key, next);
            await tx.Commit();
        }
        finally { _batch.Release(); }
    }

    public async Task<ModRelation> RelateAsync(ModRelease primary, ModRelease partner, RelationKind kind,
        FollowRule mode, string? minimum = null)
    {
        var required = kind == RelationKind.Dependency ? minimum?.Trim() ?? "" : "";
        if (primary.Id == partner.Id || !Enum.IsDefined(kind) || !Enum.IsDefined(mode) ||
            required.Length > 64 || required.Length > 0 && UpdateMatcher.MeetsRequirement(required, required) != true)
            throw new ArgumentException("Invalid mod relationship");

        await _batch.WaitAsync();
        try
        {
            var db = _conn.Db;
            var profiles = References(db, primary.Id).Where(u => !u.Locked).Select(u => u.Profile).ToHashSet();
            if (!References(db, partner.Id).Any(u => u.Kind == LoadoutKind.Default && profiles.Contains(u.Profile)))
                throw new InvalidOperationException("No shared profile");
            var existing = Relations(db).FirstOrDefault(x => x.Primary == primary.Key && x.Partner == partner.Key);
            var next = new ModRelation(existing?.Id ?? Guid.NewGuid(), primary.Key, partner.Key,
                primary.Info.Name, partner.Info.Name, kind, mode, required);
            using var tx = _conn.BeginTransaction();
            UpdateRecords.RequireUnchanged(tx, db, UpdateRecords.Relations);
            UpdateRecords.Save(tx, db, next.Key, next);
            await tx.Commit();
            return next;
        }
        finally { _batch.Release(); }
    }

    public async Task UnlinkAsync(ModRelation link)
    {
        await _batch.WaitAsync();
        try
        {
            var db = _conn.Db;
            if (UpdateRecords.Read<ModRelation>(db, link.Key) != link) throw new InvalidOperationException("Stale rule");
            using var tx = _conn.BeginTransaction();
            UpdateRecords.RequireUnchanged(tx, db, link.Key);
            UpdateRecords.Remove(tx, db, link.Key);
            await tx.Commit();
        }
        finally { _batch.Release(); }
    }

    internal static BatchReview Review(IEnumerable<ModChoice> requested, IEnumerable<ModChoice> catalog,
        ModRelation[] relations)
    {
        var selected = requested.Where(x => x.HasUpdate).ToArray();
        var rows = selected.Concat(catalog).DistinctBy(x => x.File.Key).ToDictionary(x => x.File.Key);
        var notes = new HashSet<string>();
        var blocked = new HashSet<ulong>();
        var byFile = relations.ToLookup(x => x.Primary);
        var roots = Plan(selected, rows.Values);
        var included = new Dictionary<ulong, ModChoice>();
        var pending = new Queue<ModChoice>(roots);
        while (pending.TryDequeue(out var current))
        {
            if (!included.TryAdd(current.File.Key, current)) continue;
            foreach (var rule in byFile[current.File.Key])
            {
                rows.TryGetValue(rule.Partner, out var peer);
                var canJoin = peer != null && peer.HasUpdate && peer.Installations.Any() && rule.Mode != FollowRule.Notify;
                if (canJoin)
                    foreach (var add in Plan([peer!], rows.Values)) pending.Enqueue(add);
            }
        }

        // If a required update is blocked, hold every parent waiting for it, including
        // chains. Process each newly blocked node once, even for circular user rules.
        var waiting = new Dictionary<ulong, List<ulong>>();
        var joined = new List<ModRelation>();
        foreach (var current in included.Values)
        {
            foreach (var rule in byFile[current.File.Key])
            {
                rows.TryGetValue(rule.Partner, out var peer);
                var pair = $"{rule.PrimaryName} + {rule.PartnerName}";
                var sites = current.Installations.ToArray();
                var missing = sites.Where(s => !s.Disabled && peer?.File.Uses.Any(p => p.Profile == s.Profile && !p.Disabled) != true)
                    .Select(s => s.Name).Distinct().ToArray();
                var joins = included.ContainsKey(rule.Partner) && sites.All(s => s.Disabled ||
                    peer!.Installations.Any(i => i.Profile == s.Profile && !i.Disabled));
                var version = joins ? peer!.NextVersion : peer?.File.Info.Version;
                var meets = rule.Minimum.Length == 0 || UpdateMatcher.MeetsRequirement(version, rule.Minimum) == true;
                if (rule.Mode == FollowRule.Wait && !joins ||
                    rule.Kind == RelationKind.Dependency && rule.Mode != FollowRule.Notify && (!meets || missing.Length > 0))
                {
                    blocked.Add(current.File.Key);
                    notes.Add($"{pair} · {UiText.RHeld}");
                }
                if (missing.Length > 0) notes.Add($"{pair} · {UiText.RMissing} {string.Join(", ", missing)}");
                if (!meets) notes.Add($"{rule.PartnerName} · {UiText.RMinimum} {rule.Minimum}");
                if (joins && (rule.Mode == FollowRule.Wait || rule.Kind == RelationKind.Dependency && rule.Mode != FollowRule.Notify))
                {
                    if (!waiting.TryGetValue(rule.Partner, out var parents)) waiting[rule.Partner] = parents = [];
                    parents.Add(current.File.Key);
                }
                if (joins) joined.Add(rule);
                else if (rule.Kind == RelationKind.Translation) notes.Add($"{pair} · {UiText.RUnverified}");
                else if (rule.Mode == FollowRule.Notify) notes.Add($"{pair} · {UiText.RNotify}");
            }
        }

        var held = new Queue<ulong>(blocked);
        while (held.TryDequeue(out var key))
        {
            if (!waiting.TryGetValue(key, out var parents)) continue;
            foreach (var parent in parents)
                if (blocked.Add(parent))
                {
                    held.Enqueue(parent);
                    notes.Add($"{rows[parent].File.Info.Name} · {UiText.RHeld}");
                }
        }

        // Do not pull a companion into an update solely on behalf of a held root.
        var result = new Dictionary<ulong, ModChoice>();
        pending = new Queue<ModChoice>(roots);
        while (pending.TryDequeue(out var row))
        {
            if (blocked.Contains(row.File.Key) || !result.TryAdd(row.File.Key, row)) continue;
            foreach (var rule in byFile[row.File.Key])
                if (rule.Mode != FollowRule.Notify && included.TryGetValue(rule.Partner, out var peer))
                    foreach (var add in Plan([peer], included.Values)) pending.Enqueue(add);
        }
        foreach (var link in joined.Where(r => result.ContainsKey(r.Primary)))
        {
            var status = result.ContainsKey(link.Partner) ? UiText.RJoined : UiText.RHeld;
            notes.Add($"{link.PrimaryName} + {link.PartnerName} · {status}");
        }
        return new BatchReview(result.Values.ToArray(), notes.ToArray(), relations);
    }
}
