using NexusMods.App.UI.Controls;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.App.UI.Pages;

public record LibraryFilter(LoadoutId LoadoutId, IGameData Game)
{
    internal GridSources? Snapshot { get; init; }
}
