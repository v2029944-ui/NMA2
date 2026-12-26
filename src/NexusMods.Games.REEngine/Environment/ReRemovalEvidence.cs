namespace NexusMods.Games.REEngine;

/// <summary>
/// Evidence needed to remove an unchanged file after a loss of compatibility.
/// The caller still has to authorize the operation and revalidate all inputs at the point of use.
/// </summary>
public sealed record ReRemovalEvidence(
    ReRootSelection AppliedRoot,
    ReRootSelection CurrentRoot,
    ReFileEvidence AppliedFile,
    ReFileEvidence CurrentFile)
{
    public bool OwnershipProven { get; init; }
    public int OwnerCount { get; init; }
    public bool NoBlockedOwnerExposed { get; init; }
    public bool Confirmed { get; init; }
    public bool ExclusiveLease { get; init; }
    public bool GameStopped { get; init; }
    public bool RecoveryClear { get; init; }

    public bool MeetsRemovalConditions =>
        OwnershipProven && OwnerCount == 1 && NoBlockedOwnerExposed && Confirmed &&
        ExclusiveLease && GameStopped && RecoveryClear &&
        AppliedRoot.Identity is { IsKnown: true } && AppliedRoot == CurrentRoot &&
        !string.IsNullOrWhiteSpace(AppliedRoot.Path) &&
        AppliedFile.Status == ReEvidenceStatus.Observed && CurrentFile.Status == ReEvidenceStatus.Observed &&
        AppliedFile.Identity is { IsKnown: true } && AppliedFile.Identity == CurrentFile.Identity &&
        !string.IsNullOrWhiteSpace(AppliedFile.Path) && string.Equals(AppliedFile.Path, CurrentFile.Path, StringComparison.Ordinal) &&
        ReFileFingerprint.IsDigest(AppliedFile.Sha256) &&
        StringComparer.OrdinalIgnoreCase.Equals(AppliedFile.Sha256, CurrentFile.Sha256);
}
