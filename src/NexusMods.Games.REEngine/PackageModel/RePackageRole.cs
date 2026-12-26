namespace NexusMods.Games.REEngine;

/// <summary>Logical role of an entry in a package, independent of its store or game.</summary>
public enum RePackageRole
{
    Unknown,
    Lua,
    Pak,
    Metadata,
    Directory,
}
