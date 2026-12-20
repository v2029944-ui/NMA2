using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

/// <summary>Deterministic selection over a snapshot. No writes or service resolution.</summary>
internal static class UpdatePlan
{
    internal static HashSet<EntityId?> InstalledTargets(IEnumerable<ModChoice> choices) =>
        choices.Where(c => c.HasUpdate && c.Installations.Any()).Select(c => c.Target).ToHashSet();

    // A row represents an archive. Several rows may point to the same destination archive.
    // Expanding by exact destination also covers profiles still on older releases of that variant.
    internal static ModChoice[] Expand(IEnumerable<ModChoice> requested, IEnumerable<ModChoice> catalog)
    {
        var selected = requested.Where(x => x.HasUpdate).DistinctBy(x => x.File.Id).ToArray();
        var targets = InstalledTargets(selected);
        return selected.Concat(catalog.Where(x => targets.Contains(x.Target) && x.HasUpdate && x.Installations.Any()))
            .DistinctBy(x => x.File.Id).ToArray();
    }

    internal static ModChoice[] Compare(IReadOnlyCollection<ModRelease> entries,
        IReadOnlyDictionary<EntityId, NexusModsFileMetadata.ReadOnly> available, LoadoutId? profile)
    {
        var candidates = entries.Where(x => !x.Withdrawn && x.Info.Number is { IsPrerelease: false } && x.Info.Family.Length > 0)
            .OrderByDescending(x => x.Info.Number).ThenByDescending(x => x.Added)
            .ToLookup(x => (x.Info.Family, x.Info.Anchor));
        var linked = entries.Where(x => x.Available && !x.Withdrawn && x.PageId.HasValue && (x.Linked ?? x.Info).Number is { IsPrerelease: false })
            .GroupBy(x => (x.PageId, (x.Linked ?? x.Info).Family))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => (x.Linked ?? x.Info).Number).ThenByDescending(x => x.Added).First());
        var local = entries.Select(r => r.MetadataId).OfType<EntityId>().ToHashSet();
        return entries.Select(current =>
        {
            var next = candidates[(current.Info.Family, current.Info.Anchor)]
                .FirstOrDefault(candidate => candidate.IsUpgradeOf(current));
            if (current.PageId.HasValue && linked.TryGetValue((current.PageId, (current.Linked ?? current.Info).Family), out var other) &&
                other.IsUpgradeOf(current) && (next == null || other.IsUpgradeOf(next))) next = other;
            NexusModsFileMetadata.ReadOnly? download = null;
            if (current.MetadataId is { } id && available.TryGetValue(id, out var remote) &&
                !local.Contains(remote.Id) && UsableDownload(current, remote) &&
                (next == null || UsableDownload(next, remote)))
            {
                next = null;
                download = remote;
            }
            return new ModChoice(current, next, download);
        }).OrderByDescending(x => x.HasUpdate).ThenByDescending(x => x.File.IsInstalled(profile))
            .ThenBy(x => x.File.Info.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenByDescending(x => x.File.Info.Number).ThenByDescending(x => x.File.Added).ToArray();
    }

    internal static bool UsableDownload(ModRelease file, NexusModsFileMetadata.ReadOnly remote)
    {
        if (remote.Unavailable == true || file.PageId != remote.ModPageId.Value || file.MetadataId == remote.Id) return false;
        var target = ModDetails.FromPage(remote.ModPage.Id.ToString(), remote.ModPage.Name, remote.Name, remote.Version);
        var current = file.Linked ?? file.Info;
        // A more recent upload can still be a downgrade, a beta, or another variant.
        if (target.Number is { IsPrerelease: true }) return false;
        if (current.Number != null && target.Number != null) return target.NewerThan(current);
        return string.Equals(current.Family, target.Family, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(target.Version) &&
               !string.Equals(target.Version, current.Version, StringComparison.OrdinalIgnoreCase);
    }
}
