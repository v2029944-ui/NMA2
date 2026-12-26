namespace NexusMods.Games.REEngine;

/// <summary>A proposed relative destination, never a request to create or overwrite a file.</summary>
public sealed record RePlannedEntry(RePackageEntry Entry, RePackageRole Role, string? Destination);
