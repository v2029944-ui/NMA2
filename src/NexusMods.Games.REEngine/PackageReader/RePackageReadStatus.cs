namespace NexusMods.Games.REEngine;

/// <summary>A technical result, independent of package compatibility and permission to install.</summary>
public enum RePackageReadStatus
{
    Incomplete,
    Complete,
    Missing,
    UnsafePath,
    AccessDenied,
    Busy,
    Unreadable,
    Changed,
    Unsupported,
    Empty,
    Link,
    AmbiguousName,
    RepeatedName,
    Encrypted,
    Corrupt,
    LimitExceeded,
    WorkerUnavailable,
    InvalidResponse,
    TimedOut,
}
