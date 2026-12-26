namespace NexusMods.Games.REEngine;

/// <summary>Only measured counters are supplied. Missing counts are not evidence of an empty archive.</summary>
public sealed record RePackageRead(
    RePackageTree Tree,
    RePackageReadStatus Status,
    long? SourceBytes,
    int? EntryCount,
    long? ExpandedBytes);
