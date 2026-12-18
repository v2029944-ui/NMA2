using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Controls.Navigation;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.UI.Sdk.Icons;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class NavigationViewTests(AvaloniaApp app)
{
    [Fact]
    public async Task EmptyExtensionListsKeepTheMenuAndCustomActionsFollowTheCurrentList()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var button = new LeftMenuNavButton();
            var original = Assert.IsType<ContextMenu>(button.ContextMenu);
            Assert.Equal(2, original.Items.Count);
            button.AdditionalContextMenuItems = new List<IContextMenuItem>();
            Assert.Same(original, button.ContextMenu);
            var action = new ContextMenuItem { Header = "Дополнительно", Icon = IconValues.Code };
            var hidden = new ContextMenuItem { Header = "Недоступно", IsVisible = false };
            button.AdditionalContextMenuItems = [hidden, action];
            var extended = Assert.IsType<ContextMenu>(button.ContextMenu);
            Assert.Equal(4, extended.Items.Count);
            Assert.IsType<Separator>(extended.Items[2]);
            var custom = Assert.IsType<MenuItem>(extended.Items[3]);
            Assert.Same(action.Command, custom.Command);
            Assert.Equal(action.Header, custom.Header);
            Assert.Same(action.Icon, Assert.IsType<UnifiedIcon>(custom.Icon).Value);
            button.AdditionalContextMenuItems = [];
            Assert.Equal(2, Assert.IsType<ContextMenu>(button.ContextMenu).Items.Count);
            action.Command.Dispose();
            hidden.Command.Dispose();
        });
    }

    [Fact]
    public async Task MenuFollowsTextIconToolTipCommandAndModelReplacement()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var controller = host.Window.ViewModel!.WorkspaceController;
            var first = new LeftMenuItemViewModel(controller, controller.ActiveWorkspace.Id, pageData: null)
            {
                Text = new StringComponent("Архивы"),
                Icon = IconValues.Code,
            };
            var next = new LeftMenuItemViewModel(controller, controller.ActiveWorkspace.Id, pageData: null)
            {
                Text = new StringComponent("Обновления"),
                Icon = IconValues.MoreVertical,
                ToolTip = new StringComponent("Показать версии"),
            };
            var view = new LeftMenuItemView { ViewModel = first };
            var window = new Window { Content = view, Width = 320, Height = 80 };
            try
            {
                window.Show();
                await Settle();
                var parts = view.GetVisualDescendants().OfType<Control>().ToArray();
                var button = Assert.Single(parts.OfType<LeftMenuNavButton>());
                var text = Assert.Single(parts.OfType<TextBlock>(), control => control.Name == "LabelTextBlock");
                var icon = Assert.Single(parts.OfType<UnifiedIcon>(), control => control.Name == "LeftIcon");
                var extra = Assert.Single(parts.OfType<ContentControl>(), control => control.Name == "RightContentControl");
                Assert.Equal("Архивы", text.Text);
                Assert.Same(first.Icon, icon.Value);
                Assert.Same(first.NavigateCommand, button.Command);
                Assert.Same(first, extra.Content);
                first.Icon = IconValues.Check;
                first.Text.Value.Value = "Все архивы";
                await Settle();
                Assert.Equal("Все архивы", text.Text);
                Assert.Equal("Все архивы", ToolTip.GetTip(view));
                Assert.Same(IconValues.Check, icon.Value);
                view.ViewModel = next;
                await Settle();
                first.Text.Value.Value = "Старое название";
                first.Icon = IconValues.Code;
                await Settle();
                Assert.Equal("Обновления", text.Text);
                Assert.Equal("Показать версии", ToolTip.GetTip(view));
                Assert.Same(next.NavigateCommand, button.Command);
                Assert.Same(next.Icon, icon.Value);
                Assert.Same(next, extra.Content);
                Assert.Same(next, extra.DataContext);
            }
            finally
            {
                window.Close();
                first.NavigateCommand.Dispose();
                next.NavigateCommand.Dispose();
            }

            async Task Settle()
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
            }
        });
    }
}
