using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Controls.GameWidget;
using NexusMods.App.UI.Controls.MiniGameWidget.Standard;
using NexusMods.Sdk.Games;
using NexusMods.UI.Tests.Framework;
using ReactiveUI;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GameCardOwnerTests(AvaloniaApp app, IServiceProvider services)
{
    private static async Task Idle() =>
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    private static GameInstallation ForGame(GameInstallation source, IGame game)
    {
        var location = source.LocatorResult;
        return new GameInstallation(new GameLocatorResult
        {
            Game = game,
            Path = location.Path,
            Store = location.Store,
            StoreIdentifier = location.StoreIdentifier,
            LocatorIds = location.LocatorIds,
            Locator = location.Locator,
        }, source.Locations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyModelCanRestoreItsActionWithoutReusingItForAnotherGame(bool miniature)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var first = services.GetRequiredService<IGameRegistry>().LocateGameInstallations().First();
            var next = services.GetServices<IGameData>().OfType<IGame>().First(g => g.GameId != first.Game.GameId);
            var second = ForGame(first, next);
            var originalCalls = 0;
            var nextCalls = 0;
            using var original = ReactiveCommand.Create(() => { originalCalls++; });
            using var replacement = ReactiveCommand.Create(() => { nextCalls++; });
            Control card;
            Action<GameInstallation?> assign;
            Action changeCommand;
            if (miniature)
            {
                var model = services.GetRequiredService<IMiniGameWidgetViewModel>();
                model.LocateFolderCommand = original;
                card = new MiniGameWidget { ViewModel = model };
                assign = location =>
                {
                    model.Game = location?.GetGame();
                    if (location != null) model.Name = location.Game.DisplayName;
                };
                changeCommand = () => model.LocateFolderCommand = replacement;
            }
            else
            {
                var model = services.GetRequiredService<IGameWidgetViewModel>();
                model.AddGameCommand = original;
                card = new GameWidget { ViewModel = model };
                assign = location => model.Installation = location;
                changeCommand = () => model.AddGameCommand = replacement;
            }

            var button = card.FindControl<Button>(miniature ? "ButtonGameNotFound" : "AddGameButton")!;
            var image = card.FindControl<Image>("GameImage")!;
            var window = new Window { ShowActivated = false, Content = card, Width = 640, Height = 520 };
            try
            {
                window.Show();
                await Idle();
                Assert.True(card.IsLoaded);
                for (var pass = 0; pass < 2; pass++)
                {
                    Assert.False(button.IsEffectivelyEnabled);
                    Assert.Null(button.Command);
                    Assert.Null(image.Source);
                    assign(first);
                    await Idle();
                    Assert.True(button.IsEffectivelyVisible);
                    Assert.True(button.IsEffectivelyEnabled);
                    Assert.Same(original, button.Command);
                    button.Command!.Execute(null);
                    await Idle();
                    Assert.Equal(pass + 1, originalCalls);
                    if (pass == 0)
                    {
                        assign(null);
                        await Idle();
                    }
                }

                assign(second);
                await Idle();
                Assert.False(button.IsEffectivelyEnabled);
                Assert.NotSame(original, button.Command);
                changeCommand();
                await Idle();
                Assert.True(button.IsEffectivelyEnabled);
                Assert.Same(replacement, button.Command);
                button.Command!.Execute(null);
                await Idle();
                Assert.Equal(2, originalCalls);
                Assert.Equal(1, nextCalls);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
