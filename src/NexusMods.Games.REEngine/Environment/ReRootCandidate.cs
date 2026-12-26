using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

internal sealed class ReRootCandidate(string root, ReDirectoryObservation directory)
{
    internal string Root { get; } = directory.Selection?.Path ?? root;
    internal ReRootSelection? Selection { get; } = directory.Selection;
    internal ReEvidenceStatus Status { get; private set; } = directory.Status;
    internal ReSteamCandidate? Steam { get; private set; }

    internal bool RefersTo(ReRootCandidate other) =>
        Selection is not null && Selection.Identity == other.Selection?.Identity || string.Equals(Root, other.Root, StringComparison.Ordinal);

    internal void Merge(ReRootCandidate other)
    {
        if (Selection != other.Selection || Status != other.Status)
        {
            Status = ReEvidenceStatus.Changed;
        }

        if (other.Steam is { } store) AddSteam(store);
    }

    internal void AddSteam(ReSteamCandidate source)
    {
        if (source.RootIdentity is { } observed && Selection is { } selected && observed != selected.Identity)
            Status = ReEvidenceStatus.Changed;

        var manifests = source.DepotManifests.IsDefaultOrEmpty
            ? []
            : source.DepotManifests.Distinct().Order().ToImmutableArray();
        var normalized = source with { Root = Root, DepotManifests = manifests };
        if (Steam is null)
        {
            Steam = normalized;
        }
        else if (Steam.Status != normalized.Status || Steam.BuildId != normalized.BuildId ||
                 !Steam.DepotManifests.SequenceEqual(manifests))
        {
            Steam = new ReSteamCandidate(Root, source.AppId, null, [], ReEvidenceStatus.Conflicting);
        }
    }

    internal ReInstallationEvidence Describe(ReInstallDefinition definition) =>
        new(Root, Status, Selection, Steam,
            new ReFileEvidence(definition.Executable, ReEvidenceStatus.Unspecified), [], []);
}
