namespace NexusMods.Games.REEngine;

internal sealed record ReLocalRead(
    ReEvidenceStatus Status,
    ReadOnlyMemory<byte> Bytes = default,
    RePhysicalObject? Identity = null,
    ReRootSelection? Parent = null);
