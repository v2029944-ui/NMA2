using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.DataModel.Import;

internal sealed partial class NmaScan
{
    private sealed record ProfileTree(Loadout.ReadOnly Template, HashSet<EntityId> Items,
        Dictionary<EntityId, EntityId> Owners, HashSet<Hash> Files);
    private readonly Dictionary<EntityId, ProfileTree> _profiles = [];

    private string Origin(EntityId profile) => $"nma/profile/{_identity}/{profile.Value}";

    private NmaProfile[] InspectProfiles(IGameRegistry registry, Dictionary<EntityId, NmaMod> mods, bool supportsRules)
    {
        var result = new List<NmaProfile>();
        var current = Loadout.All(_target).Where(p => p.IsVisible()).ToArray();
        var games = current.DistinctBy(p => p.InstallationId).Where(p => registry.TryGetGameInstallation(p, out _)).ToArray();
        var reserved = current.GroupBy(x => x.InstallationId)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
        foreach (var profile in Loadout.All(_source).Where(p => p.IsVisible()))
        {
            _token.ThrowIfCancellationRequested();
            var installation = profile.Installation;
            var candidates = games.Where(g => g.Installation.GameId == installation.GameId).ToArray();
            var template = candidates.Length == 1 ? candidates[0] : candidates.FirstOrDefault(g =>
                g.Installation.Store == installation.Store && string.Equals(g.Installation.Path, installation.Path,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            var present = UpdateDocument.FindByKey(_target, Origin(profile.Id))
                .Select(d => Loadout.Load(_target, d.Id)).FirstOrDefault(p => p.IsValid() && p.IsVisible());

            var tree = new ProfileTree(template, [], [], []);
            _profiles.Add(profile.Id, tree);
            var contents = InspectItems(profile, tree, mods);
            var status = contents.Status;
            var rules = supportsRules ? InspectRules(profile, tree) : 0;

            var destination = profile.Name;
            if (present.Id != default(EntityId))
            {
                destination = present.Name;
                status = NmaStatus.Existing;
            }
            else if (!supportsRules) status = NmaStatus.Incompatible;
            else if (template.Id == default(EntityId)) status = NmaStatus.GameRequired;
            else if (status == NmaStatus.Ready)
            {
                var names = reserved[template.InstallationId];
                for (var n = 1; !names.Add(destination); n++)
                    destination = profile.Name + (n == 1 ? " (NMA)" : $" (NMA {n})");
            }
            result.Add(new NmaProfile(profile.Id, profile.Name, destination, installation.Name,
                status, contents.Dependencies, contents.DisabledMods, rules, contents.HasCollections));
        }
        return result.ToArray();
    }

    private sealed record ProfileContents(NmaStatus Status, EntityId[] Dependencies, HashSet<EntityId> DisabledMods, bool HasCollections);

    private ProfileContents InspectItems(Loadout.ReadOnly profile, ProfileTree tree, Dictionary<EntityId, NmaMod> mods)
    {
        var status = NmaStatus.Ready;
        var dependencies = new HashSet<EntityId>();
        var disabledItems = new HashSet<EntityId>();
        var enabledMods = new HashSet<EntityId>();
        var hasCollections = false;
        var items = LoadoutItem.FindByLoadout(_source, profile).ToDictionary(item => item.Id);
        var children = items.Values.Where(i => i.HasParent()).ToLookup(i => i.ParentId.Value);
        // A profile can contain a snapshot of preferences, saves, and unmodified game
        // files. Only retain the mod hierarchy, including disabled groups.
        var queue = new Queue<LoadoutItem.ReadOnly>(items.Values.Where(i => !i.HasParent()));
        var visited = new HashSet<EntityId>();
        while (queue.TryDequeue(out var item))
        {
            _token.ThrowIfCancellationRequested();
            if (!visited.Add(item.Id)) { status = NmaStatus.Incompatible; break; }
            var parentSkipped = item.HasParent() && !tree.Items.Contains(item.ParentId.Value);
            foreach (var child in children[item.Id]) queue.Enqueue(child);
            if (parentSkipped || item.Contains(LoadoutOverridesGroup.OverridesFor) ||
                item.Contains(LoadoutGameFilesGroup.GameMetadata)) continue;
            tree.Items.Add(item.Id);
            if (item.Contains(LoadoutItem.Disabled) || item.HasParent() && disabledItems.Contains(item.ParentId.Value))
                disabledItems.Add(item.Id);
            if (LibraryLinkedLoadoutItem.LibraryItem.TryGetValue(item, out var library))
            {
                dependencies.Add(library);
                if (!disabledItems.Contains(item.Id)) enabledMods.Add(library);
                if (!mods.TryGetValue(library, out var mod) || mod.Status is NmaStatus.Incompatible or NmaStatus.Missing)
                    status = NmaStatus.Missing;
            }
            if (CollectionGroup.IsReadOnly.TryGetValue(item, out var locked) && locked) hasCollections = true;
            if (LoadoutItemWithTargetPath.TargetPath.TryGetValue(item, out var path) &&
                (path.Item1 != profile.Id || path.Item2 == LocationId.Saves || path.Item2 == LocationId.Unknown ||
                 !SafePath(path.Item3.ToString()))) status = NmaStatus.Incompatible;
            if (LoadoutFile.Hash.TryGetValue(item, out var hash) && hash != EmptyFile)
            {
                if (!_store.Exists(hash) && !Available(hash, LoadoutFile.Size.Get(item).Value))
                    status = NmaStatus.Missing;
                tree.Files.Add(hash);
            }
        }

        if (visited.Count != items.Count || tree.Items.Count == 0) status = NmaStatus.Incompatible;
        return new ProfileContents(status, dependencies.ToArray(), dependencies.Except(enabledMods).ToHashSet(), hasCollections);
    }

    private int InspectRules(Loadout.ReadOnly profile, ProfileTree tree)
    {
        var rules = 0;
        foreach (var rule in LoadoutItemGroupPriority.FindByLoadout(_source, profile))
        {
            if (!tree.Items.Contains(rule.TargetId)) continue;
            tree.Items.Add(rule.Id);
            rules++;
        }
        foreach (var order in SortOrder.FindByLoadout(_source, profile.Id))
        {
            // Legacy ParentEntity packs a collection or profile ID in a UInt128.
            // The target model represents collection ownership with a real reference.
            if (SortOrder.LegacyParent.TryGetValue(order, out var parent) && parent.IsT1)
            {
                if (!tree.Items.Contains(parent.AsT1.Value)) continue;
                tree.Owners.Add(order.Id, parent.AsT1.Value);
            }
            tree.Items.Add(order.Id);
            foreach (var sortItem in SortOrderItem.FindByParentSortOrder(_source, order.Id))
                tree.Items.Add(sortItem.Id);
            rules++;
        }
        return rules;
    }
}
