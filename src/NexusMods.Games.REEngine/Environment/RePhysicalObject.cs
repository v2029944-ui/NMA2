namespace NexusMods.Games.REEngine;

/// <summary>Persistent volume and object identifiers, independent of display names.</summary>
public sealed record RePhysicalObject(string VolumeId, string FileId)
{
    internal bool IsKnown => !string.IsNullOrWhiteSpace(VolumeId) && !string.IsNullOrWhiteSpace(FileId);
}
