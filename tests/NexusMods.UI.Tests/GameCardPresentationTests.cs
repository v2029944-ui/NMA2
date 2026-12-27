using System.Reactive;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI;
using NexusMods.App.UI.Controls.GameWidget;
using NexusMods.App.UI.Controls.MiniGameWidget.Standard;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Sdk;
using NexusMods.UI.Tests.Framework;
using ReactiveUI;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GameCardPresentationTests(AvaloniaApp app, IServiceProvider services)
{
    private sealed class SupportedGame(IGame game, Bitmap image, ReactiveCommand<Unit, Unit> locate)
        : AViewModel<IMiniGameWidgetViewModel>, IMiniGameWidgetViewModel
    {
        public IGame? Game { get; set; } = game;
        public GameInstallation[]? GameInstallations { get; set; } = [];
        public string Name { get; set; } = game.DisplayName;
        public bool IsFound { get; set; }
        public Bitmap Image { get; } = image;
        public ReactiveCommand<Unit, Unit> LocateFolderCommand { get; set; } = locate;
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(125, false)]
    [InlineData(150, false)]
    [InlineData(200, false)]
    [InlineData(100, true)]
    [InlineData(125, true)]
    [InlineData(150, true)]
    [InlineData(200, true)]
    public async Task DetectedGameKeepsTheNextRowStableAcrossActivation(int percent, bool light)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            // Process any pending host batch before the target controls exist.
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);

            var game = services.GetRequiredService<IGameWidgetViewModel>();
            game.Installation = services.GetRequiredService<IGameRegistry>().LocateGameInstallations().First();
            game.State = GameWidgetState.DetectedGame;
            var card = new GameWidget { ViewModel = game };
            var poster = card.FindControl<Border>("ImageSectionBorder")!;
            var add = card.FindControl<Button>("AddGameButton")!;
            var next = new Border { Height = 1 };
            var stack = new StackPanel { Children = { card, next } };
            var factor = percent / 100.0;
            var positions = new List<(bool Loaded, double Height, double Y, bool Enabled)>();
            var window = new Window
            {
                Width = 800,
                Height = 720,
                ShowActivated = false,
                RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark,
                Content = new LayoutTransformControl { LayoutTransform = new ScaleTransform(factor, factor), Child = stack },
            };
            window.LayoutUpdated += (_, _) =>
            {
                if (card.Bounds.Height > 0) positions.Add((card.IsLoaded, poster.Bounds.Height, next.Bounds.Y, add.IsEffectivelyEnabled));
            };

            try
            {
                window.Show();
                window.UpdateLayout();
                using var initial = window.CaptureRenderedFrame();
                Assert.NotNull(initial);
                await WindowHost.Flush();
                window.UpdateLayout();
                using var settled = window.CaptureRenderedFrame();
                Assert.NotNull(settled);
                Assert.True(card.IsLoaded);
                Assert.True(add.IsEffectivelyEnabled);
                Assert.NotNull(add.Command);
                Assert.Contains(positions, p => !p.Loaded);
                Assert.Contains(positions, p => p.Loaded);
                Assert.All(positions, p =>
                {
                    Assert.Equal(ImageSizes.GameTile.Height, p.Height);
                    Assert.Equal(next.Bounds.Y, p.Y);
                    if (!p.Loaded) Assert.False(p.Enabled);
                });

                card.ViewModel = null;
                Assert.False(add.IsEffectivelyEnabled);
                Assert.Null(add.Command);
                Assert.Null(card.FindControl<Image>("GameImage")!.Source);
                Assert.Null(ToolTip.GetTip(poster));
                Assert.Null(card.FindControl<TextBlock>("VersionTextBlock")!.Text);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task SupportedGameShowsOnlyItsOwnStoresNameAndActionAcrossRebinding()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var games = services.GetServices<IGameData>().OfType<IGame>().DistinctBy(g => g.GameId).ToArray();
            var first = games.First(g => g.StoreIdentifiers.GOGProductIds.IsEmpty || g.StoreIdentifiers.EGSCatalogItemId.IsEmpty);
            var second = games.First(g => g.GameId != first.GameId);
            using var firstImage = new WriteableBitmap(new PixelSize(8, 8), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var secondImage = new WriteableBitmap(new PixelSize(8, 8), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var firstAction = ReactiveCommand.Create(() => { });
            using var secondAction = ReactiveCommand.Create(() => { });
            var a = new SupportedGame(first, firstImage, firstAction);
            var b = new SupportedGame(second, secondImage, secondAction);
            var card = new MiniGameWidget { ViewModel = a };
            var name = card.FindControl<TextBlock>("NameTextBlock")!;
            var icon = card.FindControl<Image>("GameImage")!;
            var action = card.FindControl<Button>("ButtonGameNotFound")!;
            var window = new Window { ShowActivated = false, Content = card };

            void Verify(SupportedGame model)
            {
                var stores = model.Game!.StoreIdentifiers;
                Assert.Equal(model.Name, name.Text);
                Assert.Equal(model.Name, ToolTip.GetTip(name));
                Assert.Equal($"{UiText.LocateGameFolder} · {model.Name}", AutomationProperties.GetName(action));
                Assert.Same(model.Image, icon.Source);
                Assert.Equal(!stores.SteamAppIds.IsEmpty, card.FindControl<Grid>("SteamGrid")!.IsVisible);
                Assert.Equal(!stores.GOGProductIds.IsEmpty, card.FindControl<Grid>("GogGrid")!.IsVisible);
                Assert.Equal(!stores.EGSCatalogItemId.IsEmpty, card.FindControl<Grid>("EpicGrid")!.IsVisible);
            }

            try
            {
                Verify(a);
                Assert.False(action.IsEffectivelyEnabled);
                Assert.Null(action.Command);
                window.Show();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                await WindowHost.Flush();
                Verify(a);
                Assert.True(action.IsEffectivelyEnabled);
                Assert.Same(firstAction, action.Command);

                card.ViewModel = b;
                Verify(b);
                Assert.Same(secondAction, action.Command);
                card.ViewModel = null;
                Assert.False(action.IsEffectivelyEnabled);
                Assert.Null(action.Command);
                Assert.Null(name.Text);
                Assert.Null(ToolTip.GetTip(name));
                Assert.Null(icon.Source);
                Assert.Equal(UiText.LocateGameFolder, AutomationProperties.GetName(action));
                Assert.False(card.FindControl<Grid>("SteamGrid")!.IsVisible);
                Assert.False(card.FindControl<Grid>("GogGrid")!.IsVisible);
                Assert.False(card.FindControl<Grid>("EpicGrid")!.IsVisible);

                card.ViewModel = a;
                await WindowHost.Flush();
                Verify(a);
                Assert.Same(firstAction, action.Command);
                window.Content = null;
                using var detached = window.CaptureRenderedFrame();
                Assert.NotNull(detached);
                await WindowHost.Flush();
                Assert.False(card.IsLoaded);
                Assert.False(action.IsEffectivelyEnabled);
                Assert.Null(action.Command);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
