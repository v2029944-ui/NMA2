namespace NexusMods.Games.REEngine;

/// <summary>The original archive entry type, before any path transformation.</summary>
public enum ReEntryKind
{
    Unknown,
    File,
    Directory,
    Link,
}
