namespace NexusMods.Games.REEngine;

/// <summary>A particular, independently established loader mode and the evidence that identified it.</summary>
public sealed record RePakMode(string Mode, string Folder, string Format, string SourceSha256);
