using System.Text.Json;
using NexusMods.Abstractions.Collections.Json;
using NexusMods.Abstractions.Logging;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Paths;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.App.UI.Pages.CollectionDownload;

/// <summary>Compare declarations in two local descriptors. No download or installation is authorized by a match.</summary>
internal sealed class CollectionRevisionDiff
{
    internal enum ChangeKind { Added, Removed, Updated, Renamed, Unchanged, Uncertain }
    internal sealed record Item(Mod Mod, int Position);
    internal sealed record Change(ChangeKind Kind, Item? Previous, Item? Target, string[] Details);

    private readonly record struct Key(GameDomain Game, ModSourceType Source, ModId ModId, RelativePath? Path, Md5Value Digest, Size Size);

    private readonly List<Change> _changes = [];
    private readonly List<string> _rules = [];
    internal IReadOnlyList<Change> Changes => _changes;
    internal IReadOnlyList<string> Rules => _rules;

    private CollectionRevisionDiff() { }

    internal static CollectionRevisionDiff Compare(CollectionRoot? previous, CollectionRoot target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Validate(target);
        if (previous != null)
        {
            Validate(previous);
            if (previous.Info.DomainName != target.Info.DomainName)
                throw new InvalidDataException("The collection belongs to a different game.");
        }

        var diff = new CollectionRevisionDiff();
        var before = diff.Index(previous?.Mods ?? [], true, token);
        var after = diff.Index(target.Mods, false, token);
        foreach (var key in before.Keys.Union(after.Keys))
        {
            token.ThrowIfCancellationRequested();
            diff.Pair(before.GetValueOrDefault(key) ?? [], after.GetValueOrDefault(key) ?? []);
        }
        diff.CompareRules(previous?.ModRules ?? [], target.ModRules);
        return diff;
    }

    private static void Validate(CollectionRoot root)
    {
        if (root.Info == null || root.Mods is not { Length: <= 20000 } || root.ModRules is not { Length: <= 50000 } ||
            root.Mods.Any(m => m?.Source == null || m.Hashes == null || m.Patches == null) ||
            root.ModRules.Any(r => r?.Source == null || r.Other == null))
            throw new InvalidDataException("Invalid or oversized collection descriptor.");
    }

    private Dictionary<Key, List<Item>> Index(Mod[] mods, bool original, CancellationToken token)
    {
        var result = new Dictionary<Key, List<Item>>();
        for (var index = 0; index < mods.Length; ++index)
        {
            token.ThrowIfCancellationRequested();
            var item = new Item(mods[index], index + 1);
            if (Identify(item.Mod) is not { } key)
            {
                Unknown(item, original);
                continue;
            }
            if (!result.TryGetValue(key, out var entries)) result.Add(key, entries = []);
            entries.Add(item);
        }
        return result;
    }

    // Never pair by name, version, or an unverified URL. A bundle path identifies a declared entry, not its bytes.
    private static Key? Identify(Mod mod)
    {
        var source = mod.Source;
        return source.Type switch
        {
            ModSourceType.NexusMods when source.ModId.Value > 0 && source.FileId.Value > 0 =>
                new Key(mod.DomainName, source.Type, source.ModId, default, default, default),
            ModSourceType.Bundle when source.FileExpression != default(RelativePath) =>
                new Key(mod.DomainName, source.Type, default, source.FileExpression, default, default),
            ModSourceType.Direct or ModSourceType.Browse when source.Md5 != default(Md5Value) && source.FileSize.Value > 0 =>
                new Key(mod.DomainName, source.Type, default, default, source.Md5, source.FileSize),
            _ => null,
        };
    }

    private void Unknown(Item item, bool original) =>
        _changes.Add(new Change(ChangeKind.Uncertain, original ? item : null, original ? null : item, []));

    private void Pair(List<Item> before, List<Item> after)
    {
        if (before.Count == 0 || after.Count == 0)
        {
            foreach (var item in before) _changes.Add(new Change(ChangeKind.Removed, item, null, []));
            foreach (var item in after) _changes.Add(new Change(ChangeKind.Added, null, item, []));
            return;
        }

        if (before.Count > 1 || after.Count > 1)
        {
            // Several archives from the same Nexus page can be different variants. Match unique file IDs first.
            var oldIds = before.ToLookup(x => x.Mod.Source.FileId);
            var newIds = after.ToLookup(x => x.Mod.Source.FileId);
            foreach (var id in oldIds.Select(g => g.Key).Union(newIds.Select(g => g.Key)))
            {
                if (id.Value > 0 && oldIds[id].Count() == 1 && newIds[id].Count() == 1)
                    ComparePair(oldIds[id].Single(), newIds[id].Single());
                else
                {
                    foreach (var item in oldIds[id]) Unknown(item, true);
                    foreach (var item in newIds[id]) Unknown(item, false);
                }
            }
            return;
        }
        ComparePair(before[0], after[0]);
    }

    private void ComparePair(Item previous, Item current)
    {
        var old = previous.Mod;
        var next = current.Mod;
        var details = new List<string>();
        if (old.Optional != next.Optional) details.Add(next.Optional ? UiText.OptionalModsTab : UiText.Required);
        if (previous.Position != current.Position) details.Add($"{UiText.ReviewUiPosition} {previous.Position} → {current.Position}");
        if (!string.Equals(old.Instructions, next.Instructions, StringComparison.Ordinal)) details.Add(UiText.ReviewUiManual);
        if (old.Patches.Count != next.Patches.Count || old.Patches.Any(entry =>
                !next.Patches.TryGetValue(entry.Key, out var hash) || !hash.Equals(entry.Value)) ||
            !old.Hashes.Select(h => (h.Path, h.MD5)).SequenceEqual(next.Hashes.Select(h => (h.Path, h.MD5))))
            details.Add(UiText.ReviewUiPatches);
        if (!string.Equals(JsonSerializer.Serialize(old.Choices), JsonSerializer.Serialize(next.Choices), StringComparison.Ordinal))
            details.Add(UiText.ReviewUiFomod);
        var renamed = !string.Equals(old.Name, next.Name, StringComparison.Ordinal);
        var modified = details.Count > 0 || !string.Equals(old.Version, next.Version, StringComparison.Ordinal)
            || old.Source.FileId != next.Source.FileId || old.Source.FileSize != next.Source.FileSize ||
            old.Source.Md5 != next.Source.Md5 || old.Source.UpdatePolicy != next.Source.UpdatePolicy ||
            !string.Equals(old.Source.Tag, next.Source.Tag, StringComparison.Ordinal) ||
            !string.Equals(old.Source.LogicalFilename, next.Source.LogicalFilename, StringComparison.Ordinal) ||
            old.Source.FileExpression != next.Source.FileExpression ||
            !string.Equals(old.Source.Url?.OriginalString, next.Source.Url?.OriginalString, StringComparison.Ordinal);
        if (renamed && modified) details.Add(UiText.ReviewUiRenamed);
        _changes.Add(new Change(modified ? ChangeKind.Updated : renamed ? ChangeKind.Renamed : ChangeKind.Unchanged,
            previous, current, details.ToArray()));
    }

    private void CompareRules(ModRule[] previous, ModRule[] current)
    {
        // Compare every field, including duplicate references and version constraints. Do not display URLs.
        static ILookup<string, ModRule> RulesByValue(ModRule[] rules) =>
            rules.ToLookup(r => JsonSerializer.Serialize(r), StringComparer.Ordinal);
        var before = RulesByValue(previous);
        var after = RulesByValue(current);
        foreach (var key in before.Select(x => x.Key).Union(after.Select(x => x.Key), StringComparer.Ordinal))
        {
            var delta = after[key].Count() - before[key].Count();
            if (delta == 0) continue;
            var rule = delta > 0 ? after[key].First() : before[key].First();
            var count = Math.Abs(delta) == 1 ? "" : $" × {Math.Abs(delta)}";
            var action = rule.Type switch
            {
                VortexModRuleType.Before => UiText.ReviewUiBefore,
                VortexModRuleType.After => UiText.ReviewUiAfter,
                _ => $"{rule.Type} ({UiText.ReviewUiAdvisory})",
            };
            var sign = delta > 0 ? "+" : "−";
            _rules.Add($"{sign} {Reference(rule.Source)} · {action} · {Reference(rule.Other)}{count}");
        }

        static string Reference(VortexModReference value) =>
            LogPrivacy.Redact(value.Tag ?? value.FileExpression ?? value.LogicalFileName ?? value.IdHint ??
                (value.FileMD5 == default(Md5Value) ? "?" : Convert.ToHexString(value.FileMD5.AsSpan())));
    }

    internal string[] Lines()
    {
        var lines = new List<string>();
        foreach (var group in _changes.GroupBy(c => c.Kind).OrderBy(g => g.Key))
        {
            var label = group.Key switch
            {
                ChangeKind.Added => UiText.ReviewUiAdded,
                ChangeKind.Removed => UiText.ReviewUiRemoved,
                ChangeKind.Updated => UiText.ReviewUiUpdated,
                ChangeKind.Renamed => UiText.ReviewUiRenamed,
                ChangeKind.Unchanged => UiText.ReviewUiUnchanged,
                _ => UiText.ReviewUiUncertain,
            };
            lines.Add($"{label} · {group.Count()}");
            foreach (var change in group)
            {
                var title = change.Kind == ChangeKind.Unchanged ? Describe(change.Target) :
                    $"{Describe(change.Previous)} → {Describe(change.Target)}";
                lines.Add(change.Details.Length == 0 ? title : $"{title}\n{string.Join(" · ", change.Details)}");
            }
        }
        lines.Add($"{UiText.ReviewUiRules} · {_rules.Count}");
        lines.AddRange(_rules);
        return lines.ToArray();

        static string Describe(Item? item)
        {
            if (item == null) return "—";
            var mod = item.Mod;
            var version = string.IsNullOrWhiteSpace(mod.Version) ? "—" : mod.Version;
            var required = mod.Optional ? UiText.OptionalModsTab : UiText.Required;
            var file = mod.Source.Type == ModSourceType.NexusMods ? $" · #{mod.Source.FileId.Value}" : "";
            return $"{mod.Name} · {version} · {required}{file}";
        }
    }
}
