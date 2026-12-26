using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.Networking.ModUpdates;

namespace NexusMods.Features.Updates;

internal sealed partial class VersionCatalog
{
    internal static FileRule Rule(IDb db, LibraryItemId id) =>
        UpdateRecords.Read<FileRule>(db, UpdateRecords.FileKey(id)) ?? new FileRule();

    internal static ModRelation[] Relations(IDb db) => UpdateRecords.All<ModRelation>(db, UpdateRecords.Relations).ToArray();
    public BatchReview Preview(IEnumerable<ModChoice> requested, IEnumerable<ModChoice> catalog) =>
        Review(requested, catalog, Relations());

    public ModRelation[] Relations() => Relations(connection.Db);

    public Task PinAsync(ModRelease file, bool pinned) => SetFileRuleAsync(file,
        rule => rule with { Pinned = pinned });

    private async Task SetFileRuleAsync(ModRelease file, Func<FileRule, FileRule> change)
    {
        await _batch.WaitAsync().ConfigureAwait(false);
        try
        {
            var db = connection.Db;
            if (!HasProvider(db, file.Id)) throw new InvalidOperationException("Missing archive");
            var current = Rule(db, file.Id);
            if (file.Pinned != current.Pinned || file.ManualMetadata != current.Metadata)
                throw new InvalidOperationException("Stale file details");
            var next = change(current);
            using var tx = connection.BeginTransaction();
            tx.ProtectArchive(db, file.Id);
            var key = UpdateRecords.FileKey(file.Id);
            UpdateRecords.RequireUnchanged(tx, db, key);
            if (next == new FileRule()) UpdateRecords.Remove(tx, db, key);
            else UpdateRecords.Save(tx, db, key, next);
            await tx.Commit().ConfigureAwait(false);
        }
        finally { _batch.Release(); }
    }

    public async Task<ModRelation> RelateAsync(ModRelease primary, ModRelease partner, RelationKind kind,
        FollowRule mode, string? minimum = null)
    {
        var required = kind == RelationKind.Dependency ? minimum?.Trim() ?? "" : "";
        if (primary.Id == partner.Id) throw new ArgumentException("A mod cannot depend on itself.", nameof(partner));
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (required.Length > 64 || required.Length > 0 && UpdateMatcher.MeetsRequirement(required, required) != true)
            throw new ArgumentException("Invalid minimum version.", nameof(minimum));

        await _batch.WaitAsync().ConfigureAwait(false);
        try
        {
            var db = connection.Db;
            var profiles = References(db, primary.Id).Where(u => !u.Locked).Select(u => u.Profile).ToHashSet();
            if (!References(db, partner.Id).Any(u => u.Kind == LoadoutKind.Default && profiles.Contains(u.Profile)))
                throw new InvalidOperationException("No shared profile");
            var existing = Relations(db).FirstOrDefault(x => x.Primary == primary.Key && x.Partner == partner.Key);
            var next = new ModRelation(existing?.Id ?? Guid.NewGuid(), primary.Key, partner.Key,
                primary.Info.Name, partner.Info.Name, kind, mode, required);
            using var tx = connection.BeginTransaction();
            tx.ProtectArchive(db, primary.Id);
            tx.ProtectArchive(db, partner.Id);
            UpdateRecords.RequireUnchanged(tx, db, UpdateRecords.Relations);
            UpdateRecords.Save(tx, db, next.Key, next);
            await tx.Commit().ConfigureAwait(false);
            return next;
        }
        finally { _batch.Release(); }
    }

    public async Task UnlinkAsync(ModRelation link)
    {
        await _batch.WaitAsync().ConfigureAwait(false);
        try
        {
            var db = connection.Db;
            if (UpdateRecords.Read<ModRelation>(db, link.Key) != link) throw new InvalidOperationException("Stale rule");
            using var tx = connection.BeginTransaction();
            tx.ProtectArchive(db, LibraryItemId.From(EntityId.From(link.Primary)));
            tx.ProtectArchive(db, LibraryItemId.From(EntityId.From(link.Partner)));
            UpdateRecords.RequireUnchanged(tx, db, link.Key);
            UpdateRecords.Remove(tx, db, link.Key);
            await tx.Commit().ConfigureAwait(false);
        }
        finally { _batch.Release(); }
    }

    // Limit the index to possible companion targets. Scanning the catalog separately for
    // every edge made even short dependency chains allocate in proportion to rows × links.
    private static Dictionary<EntityId, List<ModChoice>> IndexCompanions(
        Dictionary<ulong, ModChoice> rows, ILookup<ulong, ModRelation> byFile)
    {
        var groups = new Dictionary<EntityId, List<ModChoice>>();
        foreach (var group in byFile)
            foreach (var rule in group)
            {
                if (rule.Mode != FollowRule.Notify && rows.TryGetValue(rule.Partner, out var peer) &&
                    peer.Target is { } target)
                    groups.TryAdd(target, []);
            }

        foreach (var row in rows.Values)
        {
            if (row.Target is { } target && groups.TryGetValue(target, out var siblings) &&
                row.HasUpdate && row.Installations.Any())
                siblings.Add(row);
        }
        return groups;
    }

    private static Dictionary<ulong, ModChoice> IncludeCompanions(ModChoice[] roots,
        Dictionary<ulong, ModChoice> rows, ILookup<ulong, ModRelation> byFile, HashSet<ulong>? blocked = null)
    {
        Dictionary<EntityId, List<ModChoice>>? groups = null;
        var included = new Dictionary<ulong, ModChoice>();
        var pending = new Queue<ModChoice>(roots);
        while (pending.TryDequeue(out var current))
        {
            if (blocked?.Contains(current.File.Key) == true || !included.TryAdd(current.File.Key, current)) continue;
            foreach (var rule in byFile[current.File.Key])
            {
                if (rule.Mode == FollowRule.Notify || !rows.TryGetValue(rule.Partner, out var peer) ||
                    blocked?.Contains(peer.File.Key) == true || peer.Target is not { } target ||
                    !peer.HasUpdate || !peer.Installations.Any()) continue;

                // Preserve Plan's order: the named file first, then other eligible rows
                // sharing its destination. Repeated edges cannot add another file to this group.
                groups ??= IndexCompanions(rows, byFile);
                if (!groups.Remove(target, out var siblings)) continue;
                pending.Enqueue(peer);
                foreach (var sibling in siblings)
                    if (sibling.File.Key != peer.File.Key) pending.Enqueue(sibling);
            }
        }
        return included;
    }

    private static List<ModRelation> EvaluateRules(Dictionary<ulong, ModChoice> included,
        Dictionary<ulong, ModChoice> rows, ILookup<ulong, ModRelation> byFile, List<(ulong Owner, string Text)> notes, HashSet<ulong> blocked)
    {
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
                    .Select(s => s.Name).Distinct(StringComparer.Ordinal).ToArray();
                var joins = included.ContainsKey(rule.Partner) && sites.All(s => s.Disabled ||
                    peer!.Installations.Any(i => i.Profile == s.Profile && !i.Disabled));
                var version = joins ? peer!.NextVersion : peer?.File.Info.Version;
                var meets = rule.Minimum.Length == 0 || UpdateMatcher.MeetsRequirement(version, rule.Minimum) == true;
                if (rule.Mode == FollowRule.Wait && !joins ||
                    rule.Kind == RelationKind.Dependency && rule.Mode != FollowRule.Notify && (!meets || missing.Length > 0))
                {
                    blocked.Add(current.File.Key);
                    notes.Add((current.File.Key, $"{pair} · {UiText.RHeld}"));
                }
                if (missing.Length > 0) notes.Add((current.File.Key, $"{pair} · {UiText.RMissing} {string.Join(", ", missing)}"));
                if (!meets) notes.Add((current.File.Key, $"{rule.PartnerName} · {UiText.RMinimum} {rule.Minimum}"));
                if (joins && (rule.Mode == FollowRule.Wait || rule.Kind == RelationKind.Dependency && rule.Mode != FollowRule.Notify))
                {
                    if (!waiting.TryGetValue(rule.Partner, out var parents)) waiting[rule.Partner] = parents = [];
                    parents.Add(current.File.Key);
                }
                if (joins) joined.Add(rule);
                else if (rule.Kind == RelationKind.Translation) notes.Add((current.File.Key, $"{pair} · {UiText.RUnverified}"));
                else if (rule.Mode == FollowRule.Notify) notes.Add((current.File.Key, $"{pair} · {UiText.RNotify}"));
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
                    notes.Add((parent, $"{rows[parent].File.Info.Name} · {UiText.RHeld}"));
                }
        }

        return joined;
    }

    internal static BatchReview Review(IEnumerable<ModChoice> requested, IEnumerable<ModChoice> catalog,
        ModRelation[] relations)
    {
        var selected = requested.Where(x => x.HasUpdate).ToArray();
        var rows = selected.Concat(catalog).DistinctBy(x => x.File.Key).ToDictionary(x => x.File.Key);
        var notes = new List<(ulong Owner, string Text)>();
        var blocked = new HashSet<ulong>();
        var byFile = relations.ToLookup(x => x.Primary);
        var roots = Plan(selected, rows.Values);
        var included = IncludeCompanions(roots, rows, byFile);
        // Moving either endpoint rewrites the shared rule, including notification-only rules.
        foreach (var link in relations)
        {
            HoldIfReadOnly(link.Primary, link.Partner);
            HoldIfReadOnly(link.Partner, link.Primary);
        }

        void HoldIfReadOnly(ulong key, ulong other)
        {
            if (!included.TryGetValue(key, out var row) || !row.Installations.Any() ||
                !rows.TryGetValue(other, out var peer) || !peer.File.IsReadOnly || !blocked.Add(key)) return;
            notes.Add((key, UiText.GameChangesUnavailable));
        }

        var joined = EvaluateRules(included, rows, byFile, notes, blocked);

        // Do not pull a companion into an update solely on behalf of a held root.
        var result = blocked.Count == 0 ? included : IncludeCompanions(roots, included, byFile, blocked);
        foreach (var link in joined.Where(r => result.ContainsKey(r.Primary)))
        {
            var status = result.ContainsKey(link.Partner) ? UiText.RJoined : UiText.RHeld;
            notes.Add((link.Primary, $"{link.PrimaryName} + {link.PartnerName} · {status}"));
        }
        // A companion dropped with its sole requesting root must not leave unrelated
        // notifications behind. Keep the reasons for blocked items and deduplicate last.
        var messages = notes.Where(note => result.ContainsKey(note.Owner) || blocked.Contains(note.Owner))
            .Select(note => note.Text).Distinct(StringComparer.Ordinal).ToArray();
        return new BatchReview(result.Values.ToArray(), messages, relations);
    }
}
