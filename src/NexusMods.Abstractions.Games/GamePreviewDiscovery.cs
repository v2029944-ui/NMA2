namespace NexusMods.Abstractions.Games;

/// <summary>Preview cards can run their own discovery independently of the standard game locators.</summary>
internal sealed record GamePreviewDiscovery(bool AllowSystemLookup);
