namespace NexusMods.Games.REEngine;

/// <summary>Evidence from the reader. None does not imply that an entry can be installed.</summary>
[Flags]
public enum ReEntryTraits
{
    None = 0,
    AmbiguousName = 1,
    Encrypted = 2,
    Incomplete = 4,
    Corrupted = 8,
    NestedArchive = 16,
    Executable = 32,
}
