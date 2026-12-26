namespace NexusMods.Games.REEngine;

/// <summary>Compatibility evidence only. The deployment policy must authorize any action separately.</summary>
public sealed record ReCapabilityDecision(
    ReCapabilityStatus Status,
    ReEvidenceStatus Reason,
    string? RecordId = null,
    int? Revision = null,
    DateOnly? TestedOn = null)
{
    public bool IsCompatible => Status == ReCapabilityStatus.Available && Reason == ReEvidenceStatus.Verified;
}
