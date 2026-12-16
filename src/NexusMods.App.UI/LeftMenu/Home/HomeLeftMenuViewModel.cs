using System.Collections.ObjectModel;
using JetBrains.Annotations;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Controls.Navigation;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.App.UI.Pages.MyLoadouts;
using NexusMods.App.UI.Resources;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.UI.Sdk;
using NexusMods.UI.Sdk.Icons;
using ReactiveUI;

namespace NexusMods.App.UI.LeftMenu.Home;

[UsedImplicitly]
public class HomeLeftMenuViewModel : AViewModel<IHomeLeftMenuViewModel>, IHomeLeftMenuViewModel
{
    public WorkspaceId WorkspaceId { get; }
    public ILeftMenuItemViewModel VersionsItem { get; }
    public ILeftMenuItemViewModel ScanItem { get; }
    public ILeftMenuItemViewModel PointsItem { get; }
    public ILeftMenuItemViewModel ImportItem { get; }

    public ILeftMenuItemViewModel LeftMenuItemMyGames { get; }
    public ILeftMenuItemViewModel LeftMenuItemMyLoadouts { get; }

    public HomeLeftMenuViewModel(
        IMyGamesViewModel myGamesViewModel,
        WorkspaceId workspaceId,
        IWorkspaceController workspaceController)
    {
        WorkspaceId = workspaceId;
        VersionsItem = new ModToolContext { Tool = ModTool.Versions }.Menu(workspaceController, workspaceId);
        ScanItem = new ModToolContext { Tool = ModTool.Scan }.Menu(workspaceController, workspaceId);
        PointsItem = new ModToolContext { Tool = ModTool.Points }.Menu(workspaceController, workspaceId);
        ImportItem = new ModToolContext { Tool = ModTool.Import }.Menu(workspaceController, workspaceId);

        LeftMenuItemMyGames = new LeftMenuItemViewModel(
            workspaceController,
            WorkspaceId,
            new PageData
            {
                FactoryId = MyGamesPageFactory.StaticId,
                Context = new MyGamesPageContext(),
            }
        )
        {
            Text = new StringComponent(Language.MyGames),
            Icon = IconValues.GamepadOutline,
        };
        
        LeftMenuItemMyLoadouts = new LeftMenuItemViewModel(
            workspaceController,
            WorkspaceId,
            new PageData
            {
                FactoryId = MyLoadoutsPageFactory.StaticId,
                Context = new MyLoadoutsPageContext(),
            }
        )
        {
            Text = new StringComponent(Language.MyLoadoutsPageTitle),
            Icon = IconValues.Package,
        };
    }
}
