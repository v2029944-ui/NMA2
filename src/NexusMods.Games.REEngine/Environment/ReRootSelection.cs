namespace NexusMods.Games.REEngine;

/// <summary>Resolved path and identity. A move or replacement invalidates the selection.</summary>
public sealed record ReRootSelection(string Path, RePhysicalObject Identity);
