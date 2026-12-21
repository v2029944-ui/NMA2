using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Settings;
using NexusMods.App.UI.Windows;
using NexusMods.Sdk;
using NexusMods.Sdk.Settings;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class MainWindowActivationTests(AvaloniaApp app, IServiceProvider services)
{
    private static Action WindowCallback(MainWindow window, string name) =>
        typeof(WindowBase).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<Action>(window);

    [Fact]
    public async Task ActivationBeforeWorkspaceRestorationDoesNotNavigate()
    {
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var model = services.GetRequiredService<MainWindowViewModel>();
            var window = new MainWindow { ViewModel = model };
            try
            {
                var controller = model.WorkspaceController;
                Assert.Empty(controller.AllWorkspaces);
                Assert.Throws<InvalidOperationException>(() => { _ = controller.ActiveWorkspace; });

                // Windows can signal activation before the first Show has attached the reactive bindings.
                var activations = 0;
                window.Activated += (_, _) => activations++;
                WindowCallback(window, "HandleActivated")();
                Assert.Equal(1, activations);
                Assert.Null(window.ActiveTool);

                var shortcut = new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent,
                    Key = Key.M,
                    KeyModifiers = KeyModifiers.Control | KeyModifiers.Shift,
                };
                window.RaiseEvent(shortcut);
                Assert.False(shortcut.Handled);
                Assert.Empty(controller.AllWorkspaces);
                Assert.Throws<InvalidOperationException>(() => { _ = controller.ActiveWorkspace; });
            }
            finally
            {
                WindowCallback(window, "HandleDeactivated")();
                window.ViewModel = null;
                window.Content = null;
                services.GetRequiredService<IWindowManager>().UnregisterWindow(model);
            }
        });
    }

    [Fact]
    public async Task EachReactivationRefreshesTheVisibleAccount()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            window.OpenTool(ModTool.Account);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            var tool = Assert.IsType<ModToolsView>(window.ActiveTool);
            var account = Assert.IsType<AccountPanel>(tool.Account);
            var association = Substitute.For<INxmAssociation>();
            association.GetNxmRegistrationAsync(Arg.Any<CancellationToken>())
                .Returns(ValueTask.FromResult(new NxmRegistration(false, false, null)));
            var links = new NxmPreferences(Substitute.For<IOSInterop>(), association, Substitute.For<ISettingsManager>());
            var field = typeof(AccountPanel).GetField("_links", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);
            field.SetValue(account, links);

            var deactivate = WindowCallback(window, "HandleDeactivated");
            var activate = WindowCallback(window, "HandleActivated");
            for (var count = 1; count <= 2; count++)
            {
                deactivate();
                activate();
                Assert.Same(tool, window.ActiveTool);
                await association.Received(count).GetNxmRegistrationAsync(Arg.Any<CancellationToken>());
            }
        });
    }
}
