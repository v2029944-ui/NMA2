using NexusMods.App.UI.Controls;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.App.UI.Resources;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.UI.Sdk;
using NexusMods.UI.Sdk.Icons;

namespace NexusMods.App.UI.LeftMenu.Home;

public class HomeLeftMenuDesignViewModel : AViewModel<IHomeLeftMenuViewModel>, IHomeLeftMenuViewModel
{
    public WorkspaceId WorkspaceId { get; } = WorkspaceId.NewId();
    
    public ILeftMenuItemViewModel VersionsItem { get; } = new LeftMenuItemDesignViewModel();
    public ILeftMenuItemViewModel ScanItem { get; } = new LeftMenuItemDesignViewModel();
    public ILeftMenuItemViewModel PointsItem { get; } = new LeftMenuItemDesignViewModel();
    public ILeftMenuItemViewModel ImportItem { get; } = new LeftMenuItemDesignViewModel();

    public ILeftMenuItemViewModel LeftMenuItemMyGames { get; } = new LeftMenuItemDesignViewModel
    {
        Text = new StringComponent(Language.MyGames),
        Icon = IconValues.GamepadOutline,
    };
    public ILeftMenuItemViewModel LeftMenuItemMyLoadouts { get; } = new LeftMenuItemDesignViewModel
    {
        Text = new StringComponent(Language.MyLoadoutsPageTitle),
        Icon = IconValues.Package,
    };
    
}
