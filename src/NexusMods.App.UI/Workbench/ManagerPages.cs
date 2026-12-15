using NexusMods.App.UI.Controls.Navigation;
using NexusMods.App.UI.Pages.Diagnostics;
using NexusMods.App.UI.Pages.Diff.ApplyDiff;
using NexusMods.App.UI.Pages.Downloads;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.App.UI.Pages.MyLoadouts;
using NexusMods.App.UI.Pages.Settings;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.App.UI.Workbench;

internal static class ManagerPages
{
    internal enum Target { Games, Profiles, Settings, Downloads, Library, Diagnostics, Changes, Rules, Mods }

    public static void Open(IWorkspaceController controller, Target target, LoadoutId? profile)
    {
        var id = profile.GetValueOrDefault();
        var page = target switch
        {
            Target.Games => new PageData { FactoryId = MyGamesPageFactory.StaticId, Context = new MyGamesPageContext() },
            Target.Profiles => new PageData { FactoryId = MyLoadoutsPageFactory.StaticId, Context = new MyLoadoutsPageContext() },
            Target.Settings => new PageData { FactoryId = SettingsPageFactory.StaticId, Context = new SettingsPageContext() },
            Target.Downloads => new PageData { FactoryId = DownloadsPageFactory.StaticId, Context = new DownloadsPageContext() },
            Target.Library => new PageData { FactoryId = LibraryPageFactory.StaticId, Context = new LibraryPageContext { LoadoutId = id } },
            Target.Diagnostics => new PageData { FactoryId = DiagnosticListPageFactory.StaticId, Context = new DiagnosticListPageContext { LoadoutId = id } },
            Target.Changes => new PageData { FactoryId = ApplyDiffPageFactory.StaticId, Context = new ApplyDiffPageContext { LoadoutId = id } },
            Target.Rules or Target.Mods => new PageData
            {
                FactoryId = LoadoutPageFactory.StaticId,
                Context = new LoadoutPageContext
                {
                    LoadoutId = id,
                    GroupScope = default,
                    SelectedSubTab = target == Target.Rules ? LoadoutPageSubTabs.Rules : LoadoutPageSubTabs.Mods,
                }
            },
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };
        var workspace = target switch
        {
            Target.Games or Target.Profiles or Target.Settings => controller.ChangeOrCreateWorkspaceByContext<HomeContext>(() => page),
            Target.Downloads => controller.ChangeOrCreateWorkspaceByContext<DownloadsContext>(() => page),
            _ when profile.HasValue => controller.ChangeOrCreateWorkspaceByContext(
                (LoadoutContext context) => context.LoadoutId == id,
                () => page,
                () => new LoadoutContext { LoadoutId = id }),
            _ => throw new ArgumentNullException(nameof(profile)),
        };
        var behavior = controller.GetDefaultOpenPageBehavior(page, NavigationInput.Default);
        controller.OpenPage(workspace.Id, page, behavior);
    }
}
