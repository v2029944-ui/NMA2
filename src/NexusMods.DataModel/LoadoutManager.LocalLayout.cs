using System.Globalization;
using System.Security.Cryptography;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.DataModel;

internal partial class LoadoutManager
{
    private sealed class LocalLayout
    {
        private readonly Dictionary<string, EntityId> _items = new(StringComparer.Ordinal);
        private readonly Dictionary<EntityId, string> _keys = [];
        private readonly HashSet<string> _disabled = new(StringComparer.Ordinal);
        private readonly List<(string Key, EntityId Id, ConflictPriority Value)> _priorities = [];
        private readonly Dictionary<string, List<(string Key, EntityId Id, int Value)>> _orders = new(StringComparer.Ordinal);

        internal LayoutFile File { get; }
        internal string Game { get; }
        internal string Revision { get; }
        internal int Mods { get; private set; }

        internal LocalLayout(IDb db, LoadoutId source, CancellationToken token, bool forExport = false)
        {
            token.ThrowIfCancellationRequested();
            var profile = Loadout.Load(db, source);
            if (!profile.IsValid() || (profile.LoadoutKind != LoadoutKind.Default &&
                !(forExport && profile.LoadoutKind == LoadoutKind.Checkpoint))) throw new InvalidDataException();
            ValidateLayoutName(profile.Name);
            Revision = profile.Revision.ToString(CultureInfo.InvariantCulture);
            Game = profile.Installation.GameId.ToString();

            IndexItems(db, profile, token);
            IndexPriorities(db, profile);
            IndexOrders(db, profile, token);
            var content = Digest(_items.Keys.Order(StringComparer.Ordinal).ToArray());
            File = new LayoutFile(LayoutVersion, profile.Installation.GameId.Value, profile.Name, content,
                _disabled.Order(StringComparer.Ordinal).ToArray(), _priorities.Select(p => p.Key).ToArray(),
                _orders.OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => new LayoutOrder(x.Key, x.Value.Select(v => v.Key).ToArray())).ToArray());
        }

        private void IndexItems(IDb db, Loadout.ReadOnly profile, CancellationToken token)
        {
            var items = LoadoutItem.FindByLoadout(db, profile).ToArray();
            var children = items.Where(x => x.HasParent()).ToLookup(x => x.ParentId.Value);
            var queue = new Queue<LoadoutItem.ReadOnly>(items.Where(x => !x.HasParent()));
            var visited = 0;
            while (queue.TryDequeue(out var item))
            {
                token.ThrowIfCancellationRequested();
                visited++;
                foreach (var child in children[item.Id]) queue.Enqueue(child);

                // Keep game snapshots and personal overrides from the local template, untouched.
                var parent = string.Empty;
                if (item.Contains(LoadoutOverridesGroup.OverridesFor) || item.Contains(LoadoutGameFilesGroup.GameMetadata) ||
                    item.HasParent() && !_keys.TryGetValue(item.ParentId.Value, out parent)) continue;

                var kind = item.Contains(LoadoutItemGroup.Group) ? "group" : "item";
                var name = item.Name;
                if (CollectionGroup.IsReadOnly.TryGetValue(item, out var locked))
                {
                    kind = locked ? "collection" : "user";
                    if (!locked) name = string.Empty; // The default collection name depends on the UI language.
                }

                var archive = string.Empty;
                if (LibraryLinkedLoadoutItem.LibraryItem.TryGetValue(item, out var library))
                {
                    var file = LibraryFile.Load(db, library);
                    if (!file.IsValid()) throw new InvalidDataException();
                    archive = file.Hash.Value.ToString("X16", CultureInfo.InvariantCulture);
                    Mods++;
                }

                var path = string.Empty;
                if (LoadoutItemWithTargetPath.TargetPath.TryGetValue(item, out var target))
                {
                    if (target.Item1 != profile.Id) throw new InvalidDataException();
                    path = FormattableString.Invariant($"{target.Item2.Value}/{target.Item3}");
                }
                var content = LoadoutFile.Hash.TryGetValue(item, out var hash)
                    ? hash.Value.ToString("X16", CultureInfo.InvariantCulture) : string.Empty;
                var key = Digest(parent, kind, name, archive, path, content);
                if (!_items.TryAdd(key, item.Id)) throw new InvalidDataException();
                _keys.Add(item.Id, key);
                if (item.Contains(LoadoutItem.Disabled)) _disabled.Add(key);
            }
            if (visited != items.Length) throw new InvalidDataException();
        }

        private void IndexPriorities(IDb db, Loadout.ReadOnly profile)
        {
            var targets = new HashSet<EntityId>();
            foreach (var rule in LoadoutItemGroupPriority.FindByLoadout(db, profile).OrderBy(x => x.Priority))
            {
                if (!_keys.TryGetValue(rule.TargetId.Value, out var key)) continue;
                if (!targets.Add(rule.TargetId.Value) || _priorities.Count > 0 && _priorities[^1].Value == rule.Priority)
                    throw new InvalidDataException();
                _priorities.Add((key, rule.Id, rule.Priority));
            }
        }

        private void IndexOrders(IDb db, Loadout.ReadOnly profile, CancellationToken token)
        {
            var identifiers = db.AttributeCache.AllAttributeIds.Where(x =>
                    string.Equals(x.ToString(), "NexusMods.Games.RedEngine.Cyberpunk2077.RedModSortableEntry/RedModFolderName", StringComparison.Ordinal))
                .Select(x => db.AttributeCache.GetAttributeId(x)).ToHashSet();
            foreach (var order in SortOrder.FindByLoadout(db, profile))
            {
                var owner = order.ParentEntity;
                var parent = owner.IsT0 ? string.Empty : _keys.GetValueOrDefault(owner.AsT1.Value);
                if (parent == null) throw new InvalidDataException();
                var key = Digest(parent, order.SortOrderTypeId.ToString("N"));
                if (!_orders.TryAdd(key, [])) throw new InvalidDataException();
                var entries = _orders[key];
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in SortOrderItem.FindByParentSortOrder(db, order.Id).OrderBy(x => x.SortIndex))
                {
                    token.ThrowIfCancellationRequested();
                    string? identity = null;
                    foreach (var d in db.Get(item.Id))
                    {
                        if (identifiers.Contains(d.A)) identity = Convert.ToHexString(SHA256.HashData(d.ValueSpan));
                    }
                    if (identity == null || !seen.Add(identity) || entries.Count > 0 && entries[^1].Value == item.SortIndex)
                        throw new InvalidDataException();
                    entries.Add((identity, item.Id, item.SortIndex));
                }
            }
        }

        internal LayoutChanges Compare(LayoutFile input)
        {
            if (input.Game != File.Game || !string.Equals(input.Content, File.Content, StringComparison.Ordinal) || input.Orders.Length != _orders.Count)
                throw new InvalidDataException();
            var changes = new LayoutChanges();
            var disabled = input.Disabled.ToHashSet(StringComparer.Ordinal);
            if (disabled.Count != input.Disabled.Length || disabled.Any(key => key == null || !_items.ContainsKey(key)))
                throw new InvalidDataException();
            foreach (var key in disabled.Except(_disabled, StringComparer.Ordinal)) changes.Disabled.Add(_items[key], true);
            foreach (var key in _disabled.Except(disabled, StringComparer.Ordinal)) changes.Disabled.Add(_items[key], false);

            Permute(_priorities, input.Priorities, changes.Priorities);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var order in input.Orders)
            {
                if (order == null || !seen.Add(order.Key) || !_orders.TryGetValue(order.Key, out var entries))
                    throw new InvalidDataException();
                Permute(entries, order.Entries, changes.SortIndices);
            }
            return changes;
        }

        // Only reuse local ranks. A file cannot introduce an arbitrary priority, sort index or group.
        private static void Permute<T>(List<(string Key, EntityId Id, T Value)> local, string[] requested,
            Dictionary<EntityId, T> changes)
        {
            if (requested.Length != local.Count) throw new InvalidDataException();
            var available = local.ToDictionary(x => x.Key, StringComparer.Ordinal);
            for (var i = 0; i < requested.Length; i++)
            {
                if (requested[i] is not { } key || !available.Remove(key, out var original))
                    throw new InvalidDataException();
                if (original.Id != local[i].Id) changes.Add(original.Id, local[i].Value);
            }
        }
    }
}
