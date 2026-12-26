namespace NexusMods.Games.REEngine;

/// <summary>Expected local file evidence. A file version may be an additional requirement.</summary>
public sealed record ReFileFingerprint(string Path, string Sha256, string? Version = null)
{
    internal static bool IsDigest(string? digest) => digest is { Length: 64 } && digest.All(char.IsAsciiHexDigit);

    internal bool Matches(ReFileEvidence file) =>
        file.Status == ReEvidenceStatus.Observed && file.Identity is { IsKnown: true } &&
        StringComparer.OrdinalIgnoreCase.Equals(Path, file.Path) &&
        IsDigest(Sha256) && StringComparer.OrdinalIgnoreCase.Equals(Sha256, file.Sha256) &&
        (Version is null || !string.IsNullOrWhiteSpace(Version) && string.Equals(Version, file.Version, StringComparison.Ordinal));
}
