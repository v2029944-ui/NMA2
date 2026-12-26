using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>
/// Compares an immutable observation with a supplied set of references. Its decisions only explain
/// compatibility. Discovery supplies no permissions and accepts no references from a package.
/// </summary>
public static class ReCompatibility
{
    public static ReInstallationReport Assess(
        ReInstallDefinition definition,
        ReInstallationEvidence evidence,
        ImmutableArray<ReCompatibilityRecord> references = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(evidence);

        var installation = InspectInstallation(definition, evidence);
        var applicable = installation != ReEvidenceStatus.Observed || references.IsDefaultOrEmpty
            ? []
            : references.Where(r => Applies(r.Build, definition)).ToArray();
        var builds = applicable.Where(r => MatchesBuild(r.Build, evidence)).ToArray();
        if (installation == ReEvidenceStatus.Observed)
        {
            installation = builds.Length > 0 ? ReEvidenceStatus.Verified :
                applicable.Length > 0 ? ReEvidenceStatus.UnknownBuild : ReEvidenceStatus.NoRecord;
        }

        else if (installation == ReEvidenceStatus.Verified)
        {
            // A reader cannot supply its own trust result.
            installation = ReEvidenceStatus.Conflicting;
        }

        var loader = InspectFiles(definition.LoaderFiles, evidence.Loaders);
        var reason = installation switch
        {
            ReEvidenceStatus.Verified => loader,
            ReEvidenceStatus.NoRecord when loader != ReEvidenceStatus.Observed => loader,
            _ => installation,
        };
        ReCapabilityDecisions decisions;
        if (reason == ReEvidenceStatus.Observed)
        {
            decisions = AssessLoaders(builds, evidence);
        }
        else
        {
            var unavailable = Unavailable(reason);
            decisions = new ReCapabilityDecisions(unavailable, unavailable, unavailable);
        }

        return new ReInstallationReport(evidence, definition.GameKey, definition.RulesVersion, installation, decisions);
    }

    private static ReEvidenceStatus InspectInstallation(ReInstallDefinition definition, ReInstallationEvidence evidence)
    {
        if (evidence.RootStatus != ReEvidenceStatus.Observed) return evidence.RootStatus;
        if (evidence.Selection is not { Identity.IsKnown: true } root || string.IsNullOrWhiteSpace(root.Path))
            return ReEvidenceStatus.Unspecified;
        if (!string.Equals(root.Path, evidence.Root, StringComparison.Ordinal)) return ReEvidenceStatus.Changed;
        if (evidence.Steam is not { } steam) return ReEvidenceStatus.Unspecified;
        if (steam.RootIdentity is { } observed && observed != root.Identity) return ReEvidenceStatus.Changed;
        if (steam.Status != ReEvidenceStatus.Observed) return steam.Status;
        if (steam.AppId != definition.SteamAppId || !string.Equals(steam.Root, root.Path, StringComparison.Ordinal))
            return ReEvidenceStatus.Conflicting;

        var executable = evidence.Executable;
        if (executable.Status != ReEvidenceStatus.Observed) return executable.Status;
        if (string.IsNullOrWhiteSpace(executable.Path) ||
            !StringComparer.OrdinalIgnoreCase.Equals(executable.Path, definition.Executable) ||
            !ReFileFingerprint.IsDigest(executable.Sha256) || executable.Identity is not { IsKnown: true })
            return ReEvidenceStatus.Unverified;

        if (!definition.LayoutFiles.IsDefaultOrEmpty)
        {
            var layout = InspectFiles(definition.LayoutFiles, evidence.LayoutFiles, layoutOnly: true);
            if (layout != ReEvidenceStatus.Observed) return layout;
            if (evidence.LayoutFiles.Any(f => f.Identity == executable.Identity ||
                    !evidence.RequiredFiles.IsDefaultOrEmpty && evidence.RequiredFiles.Any(c => c.Identity == f.Identity)))
                return ReEvidenceStatus.Conflicting;
        }

        var content = InspectFiles(definition.RequiredFiles, evidence.RequiredFiles);
        if (content != ReEvidenceStatus.Observed) return content;
        return evidence.RequiredFiles.Any(f => f.Identity == executable.Identity ||
                StringComparer.OrdinalIgnoreCase.Equals(f.Path, executable.Path))
            ? ReEvidenceStatus.Conflicting
            : ReEvidenceStatus.Observed;
    }

    private static ReEvidenceStatus InspectFiles(ImmutableArray<string> expected, ImmutableArray<ReFileEvidence> files,
        bool layoutOnly = false)
    {
        if (expected.IsDefaultOrEmpty || files.IsDefaultOrEmpty) return ReEvidenceStatus.Unspecified;
        if (files.Length != expected.Length) return ReEvidenceStatus.Conflicting;
        var names = new HashSet<string>(expected, StringComparer.OrdinalIgnoreCase);
        var identities = new HashSet<RePhysicalObject>();
        foreach (var file in files)
        {
            if (file.Status != ReEvidenceStatus.Observed) return file.Status;
            if (string.IsNullOrWhiteSpace(file.Path) || !names.Remove(file.Path) ||
                file.Identity is not { IsKnown: true } identity || !identities.Add(identity))
                return ReEvidenceStatus.Conflicting;
            if (layoutOnly ? file.Length is not > 0 : !ReFileFingerprint.IsDigest(file.Sha256))
                return ReEvidenceStatus.Unverified;
        }

        return ReEvidenceStatus.Observed;
    }

    private static bool Applies(ReBuildReference build, ReInstallDefinition definition) =>
        !string.IsNullOrWhiteSpace(build.GameKey) && string.Equals(build.GameKey, definition.GameKey, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(build.RulesVersion) && string.Equals(build.RulesVersion, definition.RulesVersion, StringComparison.Ordinal) &&
        build.SteamAppId != 0 && build.SteamAppId == definition.SteamAppId;

    private static bool MatchesBuild(ReBuildReference build, ReInstallationEvidence evidence) =>
        evidence.Steam is { } steam && build.Executable.Matches(evidence.Executable) &&
        MatchesFiles(build.RequiredFiles, evidence.RequiredFiles) &&
        (build.BuildId is null || build.BuildId > 0 && build.BuildId == steam.BuildId) &&
        (build.DepotManifests.IsDefaultOrEmpty || !steam.DepotManifests.IsDefaultOrEmpty &&
            build.DepotManifests.All(id => id > 0 && steam.DepotManifests.Contains(id)));

    private static bool MatchesFiles(ImmutableArray<ReFileFingerprint> references, ImmutableArray<ReFileEvidence> files) =>
        !references.IsDefaultOrEmpty && !files.IsDefaultOrEmpty && references.Length == files.Length &&
        files.All(file => references.Any(reference => reference.Matches(file)));

    private static ReCapabilityDecisions AssessLoaders(ReCompatibilityRecord[] builds, ReInstallationEvidence evidence)
    {
        if (evidence.Loaders.Any(f => f.Identity == evidence.Executable.Identity ||
                evidence.RequiredFiles.Any(file => file.Identity == f.Identity)))
        {
            var conflict = Unavailable(ReEvidenceStatus.Conflicting);
            return new ReCapabilityDecisions(conflict, conflict, conflict);
        }

        var matches = builds.Where(r => MatchesFiles(r.Loaders, evidence.Loaders)).ToArray();
        if (matches.Length == 0)
        {
            var failure = Unavailable(builds.Any(r => HasCopiedVersion(r, evidence))
                ? ReEvidenceStatus.Foreign
                : ReEvidenceStatus.UnknownBuild);
            return new ReCapabilityDecisions(failure, failure, failure);
        }

        var lua = Decide(matches, ReCapabilityKind.Lua, evidence.PakMode);
        var pak = Decide(matches, ReCapabilityKind.Pak, evidence.PakMode);
        var mixed = !lua.IsCompatible ? Unavailable(lua.Reason) :
            !pak.IsCompatible ? Unavailable(pak.Reason) : Decide(matches, ReCapabilityKind.Mixed, evidence.PakMode);
        return new ReCapabilityDecisions(lua, pak, mixed);
    }

    private static bool HasCopiedVersion(ReCompatibilityRecord record, ReInstallationEvidence evidence) =>
        !record.Loaders.IsDefaultOrEmpty && record.Loaders.Any(reference => reference.Version is not null &&
            evidence.Loaders.Any(file => StringComparer.OrdinalIgnoreCase.Equals(file.Path, reference.Path) &&
                string.Equals(file.Version, reference.Version, StringComparison.Ordinal) &&
                !StringComparer.OrdinalIgnoreCase.Equals(file.Sha256, reference.Sha256)));

    private static ReCapabilityDecision Decide(ReCompatibilityRecord[] matches, ReCapabilityKind kind, RePakMode? mode)
    {
        var entries = matches.Where(r => r.Kind == kind).ToArray();
        if (entries.Length == 0) return Unavailable(ReEvidenceStatus.NoRecord);
        if (kind != ReCapabilityKind.Lua)
        {
            if (mode is null || string.IsNullOrWhiteSpace(mode.Mode) || string.IsNullOrWhiteSpace(mode.Format) ||
                string.IsNullOrWhiteSpace(mode.Folder) || !ReFileFingerprint.IsDigest(mode.SourceSha256))
                return Unavailable(ReEvidenceStatus.UnknownMode);
            entries = entries.Where(r => r.PakMode == mode).ToArray();
            if (entries.Length == 0) return Unavailable(ReEvidenceStatus.UnknownMode);
        }

        var revoked = Array.Find(entries, static r => r.Revoked);
        if (revoked is not null)
            return new ReCapabilityDecision(ReCapabilityStatus.Prohibited, ReEvidenceStatus.Revoked,
                revoked.Id, revoked.Revision, revoked.TestedOn);
        var entry = entries[0];
        if (entries.Length != 1 || entry.Revision <= 0 || string.IsNullOrWhiteSpace(entry.Id) || entry.TestedOn == default)
            return Unavailable(ReEvidenceStatus.Conflicting);
        return new ReCapabilityDecision(ReCapabilityStatus.Available, ReEvidenceStatus.Verified,
            entry.Id, entry.Revision, entry.TestedOn);
    }

    private static ReCapabilityDecision Unavailable(ReEvidenceStatus reason) =>
        new(reason switch
        {
            ReEvidenceStatus.Missing => ReCapabilityStatus.MissingDependency,
            ReEvidenceStatus.Changed => ReCapabilityStatus.Changed,
            ReEvidenceStatus.Foreign or ReEvidenceStatus.Revoked or ReEvidenceStatus.UnsafePath => ReCapabilityStatus.Prohibited,
            _ => ReCapabilityStatus.Unverified,
        }, reason);
}
