using System.Reactive.Subjects;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Controls.GameWidget;
using NexusMods.Sdk.Games;
using NexusMods.UI.Tests.Framework;
using ReactiveUI;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GameCardCommandTests(AvaloniaApp app, IServiceProvider services)
{
    private static async Task Idle() =>
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    [Fact]
    public async Task EveryInstalledGameActionKeepsItsOwnerAndRespectsCanExecuteAfterReactivation()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var source = services.GetRequiredService<IGameRegistry>().LocateGameInstallations().First();
            var installation = new GameInstallation(new GameLocatorResult
            {
                Game = source.Game,
                Store = GameStore.ManuallyAdded,
                Locator = Assert.IsAssignableFrom<IGameLocator>(services.GetRequiredService<IManualGameFolders>()),
                LocatorIds = source.LocatorResult.LocatorIds,
                Path = source.LocatorResult.Path,
                StoreIdentifier = source.LocatorResult.StoreIdentifier,
            }, source.Locations);
            var calls = new List<string>();
            using var enabled = new BehaviorSubject<bool>(false);
            using var managed = new BehaviorSubject<bool>(false);
            using var add = ReactiveCommand.Create(() => calls.Add("add"), enabled);
            using var forget = ReactiveCommand.Create(() => calls.Add("forget"), enabled);
            using var view = ReactiveCommand.Create(() => calls.Add("view"), enabled);
            using var remove = ReactiveCommand.Create(() => calls.Add("remove"), enabled);
            var model = services.GetRequiredService<IGameWidgetViewModel>();
            model.Installation = installation;
            model.AddGameCommand = add;
            model.ForgetFolderCommand = forget;
            model.ViewGameCommand = view;
            model.RemoveAllLoadoutsCommand = remove;
            model.IsManagedObservable = managed;
            var card = new GameWidget { ViewModel = model };
            var actions = new[]
            {
                (Button: card.FindControl<Button>("AddGameButton")!, Command: add, Managed: false),
                (Button: card.FindControl<Button>("ForgetFolder")!, Command: forget, Managed: false),
                (Button: card.FindControl<Button>("ViewGameButton")!, Command: view, Managed: true),
                (Button: card.FindControl<Button>("RemoveGameButton")!, Command: remove, Managed: true),
            };
            var window = new Window { ShowActivated = false, Width = 640, Height = 520 };
            try
            {
                window.Show();
                for (var pass = 0; pass < 2; pass++)
                {
                    window.Content = card;
                    await Idle();
                    foreach (var (button, command, isManaged) in actions)
                    {
                        managed.OnNext(isManaged);
                        await Idle();
                        Assert.True(button.IsEffectivelyVisible);
                        Assert.False(button.IsEffectivelyEnabled);
                        Assert.Same(command, button.Command);
                        enabled.OnNext(true);
                        await Idle();
                        Assert.True(button.IsEffectivelyEnabled);
                        button.Command!.Execute(null);
                        await Idle();
                        enabled.OnNext(false);
                        await Idle();
                        Assert.False(button.IsEffectivelyEnabled);
                    }

                    window.Content = null;
                    await Idle();
                    foreach (var action in actions)
                    {
                        Assert.Null(action.Button.Command);
                        Assert.False(action.Button.IsEffectivelyEnabled);
                    }
                }

                Assert.Equal(new[] { "add", "forget", "view", "remove", "add", "forget", "view", "remove" }, calls);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
