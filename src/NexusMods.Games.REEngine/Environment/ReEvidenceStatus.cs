namespace NexusMods.Games.REEngine;

/// <summary>Observed describes a completed read. Only a matching reference can yield Verified.</summary>
public enum ReEvidenceStatus
{
    Unspecified,
    Observed,
    Unverified,
    Verified,
    Missing,
    Foreign,
    UnknownBuild,
    UnknownMode,
    NoRecord,
    Revoked,
    Conflicting,
    Ambiguous,
    Changed,
    Busy,
    AccessDenied,
    Unreadable,
    UnsafePath,
    TooLarge,
}
