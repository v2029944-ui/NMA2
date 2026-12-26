using static NexusMods.Games.REEngine.RePackageIssueCode;
using static NexusMods.Games.REEngine.RePackageSeverity;

namespace NexusMods.Games.REEngine;

/// <summary>
/// Build a deterministic preview from the whole archive snapshot. No file system access,
/// image loading, network calls or execution, even if a provider supplied a content reader.
/// </summary>
public static class RePackageInspector
{
    public static RePackagePlan Inspect(
        ReGameDefinition? game,
        RePackageTree tree,
        RePackageOrigin? origin = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        cancellationToken.ThrowIfCancellationRequested();
        var issues = new List<RePackageIssue>();
        var evidence = new RePackageEvidence(issues);
        var complete = evidence.Read(tree, cancellationToken);
        var parts = evidence.Parts;
        parts.Sort(static (left, right) => Compare(left.Entry, right.Entry));
        var collisions = new RePackageCollisions(issues);
        collisions.Check(parts, destinations: false, cancellationToken);

        var rules = game is null ? null : RePackageRules.Create(game);
        var metadata = new RePackageMetadata();
        string? wrapper = null;
        if (rules is null)
        {
            issues.Add(new RePackageIssue(RulesMissing, Blocked));
        }
        else
        {
            CheckOrigin(rules.Definition, origin, issues);
            if (complete) wrapper = rules.Wrapper(parts, issues, cancellationToken);
            new RePackageLayout(rules, issues).Assign(parts, wrapper, complete, cancellationToken);
            if (complete)
            {
                collisions.Check(parts, destinations: true, cancellationToken);
                metadata = RePackageIni.Inspect(parts, issues, cancellationToken);
                ExplainExcluded(parts, issues, cancellationToken);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        parts.Sort(static (left, right) =>
        {
            var order = StringComparer.OrdinalIgnoreCase.Compare(left.Destination, right.Destination);
            return order != 0 ? order : Compare(left.Entry, right.Entry);
        });
        issues.Sort(static (left, right) =>
        {
            var order = left.Severity.CompareTo(right.Severity);
            if (order == 0) order = string.CompareOrdinal(left.Code, right.Code);
            if (order == 0) order = Compare(left.Entry, right.Entry);
            return order != 0 ? order : Compare(left.Other, right.Other);
        });

        var result = new RePackagePlan(game?.Key, game?.RulesVersion, RePackageNames.IsSha256(tree.Sha256) ? tree.Sha256 : null,
            wrapper, complete, origin, [.. parts.Select(p => new RePlannedEntry(p.Entry, p.Role, p.Destination))], [.. issues], metadata);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private static void CheckOrigin(ReGameDefinition game, RePackageOrigin? origin, List<RePackageIssue> issues)
    {
        if (origin?.GameKey is { } source && !string.IsNullOrWhiteSpace(source))
        {
            if (!source.Equals(game.Key, StringComparison.Ordinal)) issues.Add(new RePackageIssue(WrongGame, Blocked));
        }
        else if (origin is not { ExplicitSelection: true })
        {
            issues.Add(new RePackageIssue(SelectionRequired, PreviewOnly));
        }
    }

    private static void ExplainExcluded(List<RePackagePart> parts, List<RePackageIssue> issues, CancellationToken token)
    {
        var explained = new HashSet<RePackageEntry>(ReferenceEqualityComparer.Instance);
        foreach (var issue in issues)
        {
            if (issue.Severity == Warning) continue;
            if (issue.Entry != null) explained.Add(issue.Entry);
            if (issue.Other != null) explained.Add(issue.Other);
        }

        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            if (part.Role == RePackageRole.Unknown && !explained.Contains(part.Entry))
                issues.Add(new RePackageIssue(Unknown, PreviewOnly, part.Entry));
        }
    }

    private static int Compare(RePackageEntry? left, RePackageEntry? right)
    {
        var order = StringComparer.OrdinalIgnoreCase.Compare(left?.Name, right?.Name);
        if (order == 0) order = string.CompareOrdinal(left?.Name, right?.Name);
        if (order == 0) order = string.CompareOrdinal(left?.Sha256, right?.Sha256);
        return order != 0 ? order : Nullable.Compare(left?.Ordinal, right?.Ordinal);
    }
}
