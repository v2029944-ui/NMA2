using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>Session-only discovery. Even a match is a preview and never authorizes a write or launch.</summary>
public static class ReEnvironmentProbe
{
    private const int MaximumCandidates = 64;
    private const int MaximumFiles = 32;
    private const int MaximumManifests = 1024;

    public static Task<ReDiscoveryReport> InspectAsync(ReInstallDefinition definition, ReDiscoveryRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => Inspect(definition, request, cancellationToken), cancellationToken);
    }

    private static ReDiscoveryReport Inspect(ReInstallDefinition definition, ReDiscoveryRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var validation = Validate(definition, request);
        if (validation != ReEvidenceStatus.Observed)
            return new ReDiscoveryReport(request.Generation, DateTimeOffset.UtcNow, [], null, validation);

        var candidates = new List<ReRootCandidate>();
        if (!request.SteamCandidates.IsDefaultOrEmpty)
        {
            foreach (var source in request.SteamCandidates)
            {
                token.ThrowIfCancellationRequested();
                if (source.AppId == definition.SteamAppId) Add(candidates, source.Root, source);
            }
        }

        var explicitPath = request.ManualRoot ?? request.PreviousSelection?.Path;
        var chosen = explicitPath is not null ? Add(candidates, explicitPath, null)
            : candidates.Count == 1 ? candidates[0] : null;
        var status = SelectionStatus(request, chosen, candidates.Count);
        var reports = ImmutableArray.CreateBuilder<ReInstallationReport>(candidates.Count);
        ReInstallationReport? selected = null;
        foreach (var candidate in candidates.OrderBy(c => c.Root, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var inspect = candidate == chosen && status == ReEvidenceStatus.Observed;
            var evidence = candidate.Describe(definition);
            if (inspect) evidence = ReEnvironmentFiles.Read(definition, evidence, token);
            var report = ReCompatibility.Assess(definition, evidence);
            reports.Add(report);
            if (!inspect) continue;
            status = evidence.RootStatus;
            if (status == ReEvidenceStatus.Observed) selected = report;
        }

        token.ThrowIfCancellationRequested();
        return new ReDiscoveryReport(request.Generation, DateTimeOffset.UtcNow, reports.MoveToImmutable(), selected, status);
    }

    private static ReEvidenceStatus Validate(ReInstallDefinition definition, ReDiscoveryRequest request)
    {
        if (!request.SteamCandidates.IsDefaultOrEmpty &&
            (request.SteamCandidates.Length > MaximumCandidates ||
             request.SteamCandidates.Any(c => !c.DepotManifests.IsDefault && c.DepotManifests.Length > MaximumManifests)))
            return ReEvidenceStatus.TooLarge;
        if (definition.SteamAppId == 0 || string.IsNullOrWhiteSpace(definition.GameKey) ||
            string.IsNullOrWhiteSpace(definition.RulesVersion) || definition.RequiredFiles.IsDefault ||
            definition.LoaderFiles.IsDefault || definition.LayoutFiles.IsDefault)
            return ReEvidenceStatus.Unspecified;
        if (1L + definition.RequiredFiles.Length + definition.LoaderFiles.Length + definition.LayoutFiles.Length > MaximumFiles)
            return ReEvidenceStatus.TooLarge;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in definition.RequiredFiles.Concat(definition.LoaderFiles).Concat(definition.LayoutFiles).Prepend(definition.Executable))
        {
            if (string.IsNullOrWhiteSpace(file)) return ReEvidenceStatus.UnsafePath;
            var relative = file.Replace('/', Path.DirectorySeparatorChar);
            if (!ReLocalPath.ValidRelative(relative)) return ReEvidenceStatus.UnsafePath;
            if (!seen.Add(relative)) return ReEvidenceStatus.Conflicting;
        }

        return ReEvidenceStatus.Observed;
    }

    private static ReRootCandidate Add(List<ReRootCandidate> candidates, string path, ReSteamCandidate? steam)
    {
        var incoming = new ReRootCandidate(path, ReLocalReader.InspectDirectory(path));
        if (steam is not null) incoming.AddSteam(steam);
        var known = candidates.Find(c => c.RefersTo(incoming));
        if (known is null)
        {
            candidates.Add(incoming);
            return incoming;
        }

        known.Merge(incoming);
        return known;
    }

    private static ReEvidenceStatus SelectionStatus(ReDiscoveryRequest request, ReRootCandidate? candidate, int count)
    {
        if (candidate is null) return count == 0 ? ReEvidenceStatus.Missing : ReEvidenceStatus.Ambiguous;
        if (candidate.Status != ReEvidenceStatus.Observed) return candidate.Status;
        if (request.PreviousSelection is { } previous && candidate.Selection != previous &&
            (request.ManualRoot is null || string.Equals(previous.Path, candidate.Root, StringComparison.Ordinal) ||
                previous.Identity == candidate.Selection?.Identity))
            return ReEvidenceStatus.Changed;
        return ReEvidenceStatus.Observed;
    }
}
