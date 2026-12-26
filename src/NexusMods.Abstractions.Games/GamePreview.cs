using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;

namespace NexusMods.Abstractions.Games;

/// <summary>Display-only identity. The managed game and locator services never receive this descriptor.</summary>
public sealed record GamePreview(GameId GameId, string DisplayName, IStreamFactory IconImage, IStreamFactory TileImage);
