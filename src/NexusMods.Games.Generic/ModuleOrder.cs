using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Games.Generic;

/// <summary>Respect the profile's conflict priority among modules whose dependencies are ready.</summary>
public static class ModuleOrder
{
    public static ulong Priority(Loadout.ReadOnly loadout, SyncNodePart file)
    {
        if (!file.HaveEntityId) return 0;
        var parent = LoadoutItem.Load(loadout.Db, file.EntityId).ParentId;
        return LoadoutItemGroupPriority.FindByTarget(loadout.Db, parent)
            .Select(entry => entry.Priority.Value).FirstOrDefault();
    }

    // Inputs are already sorted by the game's own tie-breakers. A priority queue
    // preserves this order without turning each preference into a hard constraint.
    public static T[] Resolve<T>(IReadOnlyList<T> items, Func<T, string> key, Func<T, IEnumerable<string>> dependencies)
    {
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
            if (!names.TryAdd(key(items[i]), i))
                throw new InvalidDataException(string.Format(UiText.DuplicateModule, key(items[i])));

        var remaining = new int[items.Count];
        var after = new List<int>?[items.Count];
        var ready = new PriorityQueue<int, int>();
        for (var i = 0; i < items.Count; i++)
        {
            foreach (var dependency in dependencies(items[i]).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!names.TryGetValue(dependency, out var before)) continue;
                (after[before] ??= []).Add(i);
                remaining[i]++;
            }
            if (remaining[i] == 0) ready.Enqueue(i, i);
        }

        var result = new T[items.Count];
        var count = 0;
        while (ready.TryDequeue(out var next, out _))
        {
            result[count++] = items[next];
            if (after[next] is not { } outgoing) continue;
            foreach (var target in outgoing)
                if (--remaining[target] == 0) ready.Enqueue(target, target);
        }

        if (count != items.Count)
        {
            var unresolved = names.Where(pair => remaining[pair.Value] > 0).Take(10).Select(pair => pair.Key);
            throw new InvalidDataException(string.Format(UiText.ModuleCycle, string.Join(", ", unresolved)));
        }
        return result;
    }
}
