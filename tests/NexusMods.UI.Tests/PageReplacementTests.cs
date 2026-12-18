using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.App.UI.Pages.Settings;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PageReplacementTests(AvaloniaApp app)
{
    [Fact]
    public async Task ReplacingTheCurrentTabHidesPreviousControlsImmediately()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            var controller = window.ViewModel!.WorkspaceController;
            var games = new PageData { FactoryId = MyGamesPageFactory.StaticId, Context = new MyGamesPageContext() };
            var settings = new PageData { FactoryId = SettingsPageFactory.StaticId, Context = new SettingsPageContext() };
            var home = controller.ChangeOrCreateWorkspaceByContext<HomeContext>(() => games);
            var replace = new OpenPageBehavior.ReplaceTab(default, default);

            async Task Show<T>(PageData page) where T : Control
            {
                controller.OpenPage(home.Id, page, replace);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                window.UpdateLayout();
                var visible = window.GetVisualDescendants().OfType<Control>()
                    .Where(control => control is MyGamesView or SettingsView)
                    .Where(control => control.IsEffectivelyVisible);
                Assert.IsType<T>(Assert.Single(visible));
            }

            await Show<SettingsView>(settings);
            await Show<MyGamesView>(games);
            await Show<SettingsView>(settings);
        });
    }
}
