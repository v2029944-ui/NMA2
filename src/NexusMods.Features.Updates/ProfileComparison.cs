using System.Globalization;
using System.Text;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Extensions;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Features.Updates;

public sealed record ProfileComparison(bool Comparable, int SavedCount, IReadOnlyList<GroupDifference> Rows)
{
    public int Changes => Rows.Count(row => row.Changed);

    private readonly record struct State(bool Enabled, EntityId? LibraryItem, ulong? Priority)
    {
        public string Label => Enabled ? UiText.PointGroupOn : UiText.PointGroupOff;
        public string InSentence => Enabled ? UiText.PointEnabledLabel : UiText.PointDisabledLabel;
    }

    // Always read the two profiles from the same immutable revision of the database.
    // The IDs of the copied groups differ, so match their names and ancestry, then
    // cancel identical occurrences before pairing changed groups with duplicate names.
    internal static ProfileComparison Read(IDb db, LoadoutId checkpoint, LoadoutId profile, CancellationToken token)
    {
        var saved = Loadout.Load(db, checkpoint);
        var current = Loadout.Load(db, profile);
        if (!saved.IsValid() || !current.IsValid() || saved.LoadoutKind != LoadoutKind.Checkpoint || !current.IsVisible())
            throw new InvalidOperationException("Profile or checkpoint no longer available");
        if (saved.InstallationId != current.InstallationId) return new(false, 0, []);

        var before = Groups(saved, token);
        var after = Groups(current, token);
        var rows = new List<GroupDifference>();
        var changed = CompositeFormat.Parse(UiText.PointStateChanged);
        foreach (var path in before.Keys.Union(after.Keys, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var name = path.Replace("\0", "  ›  ", StringComparison.Ordinal);
            var remaining = (after.GetValueOrDefault(path) ?? []).CountBy(x => x).ToDictionary();
            var unmatched = new List<State>();
            foreach (var state in before.GetValueOrDefault(path) ?? [])
            {
                if (remaining.GetValueOrDefault(state) == 0)
                {
                    unmatched.Add(state);
                    continue;
                }
                remaining[state]--;
                rows.Add(new GroupDifference(name, state.Label, false));
            }
            var others = remaining.SelectMany(pair => Enumerable.Repeat(pair.Key, pair.Value)).ToArray();
            for (var i = 0; i < Math.Max(unmatched.Count, others.Length); i++)
            {
                var description = i >= unmatched.Count
                    ? $"{UiText.PointProfileOnly}  ·  {others[i].Label}"
                    : i >= others.Length
                        ? $"{UiText.PointSnapshotOnly}  ·  {unmatched[i].Label}"
                        : Describe(unmatched[i], others[i], changed);
                rows.Add(new GroupDifference(name, description, true));
            }
        }
        return new(true, before.Values.Sum(group => group.Count),
            rows.OrderByDescending(x => x.Changed).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray());
    }

    private static string Describe(State saved, State current, CompositeFormat changed)
    {
        var changes = new List<string>(3);
        if (saved.Enabled != current.Enabled)
            changes.Add(string.Format(CultureInfo.CurrentCulture, changed, saved.InSentence, current.InSentence));
        if (saved.LibraryItem != current.LibraryItem) changes.Add(UiText.PointArchiveChanged);
        if (saved.Priority != current.Priority) changes.Add(UiText.PointPriorityChanged);
        return string.Join("  ·  ", changes);
    }

    private static Dictionary<string, List<State>> Groups(Loadout.ReadOnly loadout, CancellationToken token)
    {
        var groups = new Dictionary<string, List<State>>(StringComparer.Ordinal);
        var priorities = new Dictionary<EntityId, ulong>();
        foreach (var rule in LoadoutItemGroupPriority.FindByLoadout(loadout.Db, loadout))
            priorities[rule.TargetId.Value] = rule.Priority.Value;
        foreach (var group in LoadoutItem.FindByLoadout(loadout.Db, loadout).OfTypeLoadoutItemGroup())
        {
            token.ThrowIfCancellationRequested();
            // Omit the built-in collection and the game's separate overrides container.
            if (group.TryGetAsCollectionGroup(out _) || group.TryGetAsLoadoutOverridesGroup(out _)) continue;
            var item = group.AsLoadoutItem();
            var names = item.GetThisAndParents()
                .Where(model => !CollectionGroup.IsReadOnly.TryGetValue(model, out var readOnly) || readOnly)
                .Select(model => model.Name).Reverse();
            var path = string.Join('\0', names);
            if (!groups.TryGetValue(path, out var states)) groups[path] = states = [];
            states.Add(new State(item.IsEnabled(),
                LibraryLinkedLoadoutItem.LibraryItem.TryGetValue(group, out var libraryId) ? libraryId : null,
                priorities.TryGetValue(item.Id, out var priority) ? priority : null));
        }
        return groups;
    }
}
