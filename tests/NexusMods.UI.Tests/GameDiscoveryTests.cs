using Avalonia.Controls;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Controls.GameWidget;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.Games.StardewValley;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GameDiscoveryTests(AvaloniaApp app)
{
    private sealed class IntermittentLocator : IGameLocator
    {
        public int Attempts { get; private set; }

        public IEnumerable<GameLocatorResult> Locate()
        {
            if (++Attempts == 1) throw new IOException("Test volume is offline");
            return [];
        }
    }

    private static IServiceCollection Services() =>
        Startup.AddTestServices(new ServiceCollection().AddLogging(),
            $"NmaDiscovery-{Guid.NewGuid():N}", inMemory: true, GameStore.ManuallyAdded);

    [Fact]
    public async Task PartialScanIsRetriedOnDiscoveryButNotForEveryProfileLookup()
    {
        var locator = new IntermittentLocator();
        await using var services = Services().AddSingleton<IGameLocator>(locator).BuildServiceProvider();
        var registry = services.GetRequiredService<IGameRegistry>();
        var discovery = Assert.IsAssignableFrom<IGameDiscovery>(registry);
        var partial = discovery.DiscoverGames();
        Assert.True(partial.HasErrors);
        var installed = Assert.Single(partial.Installations);
        for (var i = 0; i < 20; i++)
            Assert.Same(installed, Assert.Single(registry.LocateGameInstallations()));
        Assert.Equal(1, locator.Attempts);

        var complete = discovery.DiscoverGames();
        Assert.False(complete.HasErrors);
        Assert.Equal(installed.Game.GameId, Assert.Single(complete.Installations).Game.GameId);
        Assert.Equal(complete, discovery.DiscoverGames());
        Assert.Equal(2, locator.Attempts);
        registry.ClearCache();
        Assert.False(discovery.DiscoverGames().HasErrors);
        Assert.Equal(3, locator.Attempts);
    }

    [Fact]
    public async Task DisconnectedManualFolderStaysListedAndCannotBeManagedUntilItReturns()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await using var services = Services().BuildServiceProvider();
        var game = services.GetServices<IGameData>().Single(x => x.GameId == StardewValley.GameId);
        var folders = services.GetRequiredService<IManualGameFolders>();
        using var temp = services.GetRequiredService<TemporaryFileManager>().CreateFolder("OfflineGame");
        var folder = temp.Path;
        var empty = await folders.RememberAsync(game, folder);
        Assert.Equal(GameFolderStatus.Invalid, empty.Status);
        Assert.NotEmpty(empty.ExpectedFile);
        var primary = folder.Combine(empty.ExpectedFile);
        Assert.True(primary.InFolder(folder));
        primary.Parent.CreateDirectory();
        await primary.WriteAllTextAsync("stand-in executable");
        Assert.Equal(GameFolderStatus.Saved, (await folders.RememberAsync(game, folder)).Status);
        primary.Delete();

        async Task Check(bool available)
        {
            await WindowHost.OnUi(async () =>
            {
                var page = ActivatorUtilities.CreateInstance<MyGamesViewModel>(services);
                var view = new MyGamesView { DataContext = page };
                var window = new Window { Content = view, Width = 940, Height = 620 };
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    window.Show();
                    while (page.DetectionStatus == UiText.GamesSearching || page.InstalledGames.Count < 2)
                        await Task.Delay(10, timeout.Token);
                    await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    window.UpdateLayout();
                    var widget = view.GetVisualDescendants().OfType<GameWidget>()
                        .Single(x => x.ViewModel?.Installation?.Game.GameId == game.GameId);
                    Control Button(string name) => widget.GetVisualDescendants().OfType<Control>().Single(x => x.Name == name);
                    Assert.True(Button("AddGameButton").IsEffectivelyVisible);
                    Assert.Equal(available, Button("AddGameButton").IsEffectivelyEnabled);
                    Assert.True(Button("ForgetFolder").IsEffectivelyVisible);
                    Assert.True(Button("ForgetFolder").IsEffectivelyEnabled);
                    Assert.Equal(available ? string.Empty : UiText.ManualGameUnavailable, page.DetectionStatus);
                    var notice = view.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "DetectionNotice");
                    Assert.Equal(!available, notice.IsEffectivelyVisible);
                    Assert.Equal(page.DetectionStatus, notice.Text);
                }
                finally
                {
                    window.Hide();
                    window.Content = null;
                }
            });
        }

        await Check(available: false);
        Assert.False(primary.FileExists);
        await primary.WriteAllTextAsync("restored executable");
        await Check(available: true);
        Assert.Equal("restored executable", await primary.ReadAllTextAsync());
    }
}
