using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

public sealed record PendingItem(ulong Source, string Name, string From, string To,
    ulong? Local, ulong? Remote, IReadOnlyList<InstallSite> Sites)
{
    internal static PendingItem Create(ModChoice row) => new(row.File.Key, row.File.Info.Name,
        row.File.Info.Version, row.NextVersion ?? "", row.Next?.Key, row.Download?.Id.Value,
        row.Installations.Select(InstallSite.From).OrderBy(x => x.Group).ToArray());

    internal bool Matches(ModChoice row) => row.File.Key == Source && string.Equals(row.File.Info.Version, From, StringComparison.Ordinal) &&
        !row.File.Pinned && string.Equals(To, row.NextVersion, StringComparison.Ordinal) &&
        (Local.HasValue ? Local == row.Next?.Key : Remote.HasValue && Remote == (row.Download?.Id ?? row.Next?.MetadataId)?.Value) &&
        Sites.SequenceEqual(row.Installations.Select(InstallSite.From).OrderBy(x => x.Group));
}
