namespace NexusMods.Games.REEngine;

/// <summary>
/// Index the whole set before looking up ancestors. A later file may shadow a directory
/// implied by an earlier entry. Keep a witness per collision, including equal content.
/// </summary>
internal sealed class RePackageCollisions(List<RePackageIssue> issues)
{
    // Use snapshot objects, not ordinals. Malformed scans can repeat the same ordinal
    // across unrelated pairs, even though that already makes the snapshot incomplete.
    private readonly HashSet<(RePackagePart, RePackagePart)> _reported = [];

    internal void Check(List<RePackagePart> ordered, bool destinations, CancellationToken token)
    {
        var names = new Dictionary<string, RePackagePart>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in ordered)
        {
            token.ThrowIfCancellationRequested();
            if ((destinations ? part.Destination : part.Name) is not { } path) continue;
            var key = RePackageNames.Key(path);
            if (names.TryAdd(key, part)) continue;
            var existing = names[key];
            Report(existing, part);
            if (existing.IsDirectory && !part.IsDirectory) names[key] = part;
        }

        var lookup = names.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var (path, part) in names)
        {
            token.ThrowIfCancellationRequested();
            var prefix = path.AsSpan();
            while (prefix.LastIndexOf('/') is var slash && slash >= 0)
            {
                prefix = prefix[..slash];
                if (!lookup.TryGetValue(prefix, out var parent) || parent.IsDirectory) continue;
                Report(parent, part);
                break;
            }
        }
    }

    private void Report(RePackagePart first, RePackagePart second)
    {
        if (_reported.Add((first, second)))
            issues.Add(new RePackageIssue(RePackageIssueCode.Duplicate, RePackageSeverity.Blocked, first.Entry, second.Entry));
    }
}
