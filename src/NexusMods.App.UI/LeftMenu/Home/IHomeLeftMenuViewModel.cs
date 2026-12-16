using NexusMods.App.UI.LeftMenu.Items;

namespace NexusMods.App.UI.LeftMenu.Home;

public interface IHomeLeftMenuViewModel : ILeftMenuViewModel
{
    public ILeftMenuItemViewModel VersionsItem { get; }
    public ILeftMenuItemViewModel ScanItem { get; }
    public ILeftMenuItemViewModel PointsItem { get; }
    public ILeftMenuItemViewModel ImportItem { get; }

    public ILeftMenuItemViewModel LeftMenuItemMyGames { get; }
    
    public ILeftMenuItemViewModel LeftMenuItemMyLoadouts { get; }
    
}
