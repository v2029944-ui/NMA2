using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Controls.GameWidget;
using NexusMods.App.UI.Controls.MiniGameWidget.Standard;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.StandardGameLocators.TestHelpers.StubbedGames;
using NexusMods.UI.Tests.Framework;
using ReactiveUI;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GameCardArtworkLifetimeTests(AvaloniaApp app, IServiceProvider services)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private sealed class ImageStream(byte[] bytes, TaskCompletionSource consumed) : MemoryStream(bytes, writable: false)
    {
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) consumed.TrySetResult();
        }
    }

    private sealed class DelayedImage(IStreamFactory source) : IStreamFactory
    {
        public RelativePath FileName => source.FileName;
        public readonly TaskCompletionSource Reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Consumed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<Stream> GetStreamAsync()
        {
            Reading.TrySetResult();
            await Release.Task.WaitAsync(Timeout);
            await using var stream = await source.GetStreamAsync();
            using var data = new MemoryStream();
            await stream.CopyToAsync(data);
            return new ImageStream(data.ToArray(), Consumed);
        }
    }

    private sealed class DelayedGame(IServiceProvider provider, DelayedImage asset) : StubbedGame(provider), IGameData
    {
        IStreamFactory IGameData.IconImage => asset;
        IStreamFactory IGameData.TileImage => asset;
    }

    private static GameInstallation TestInstallation(GameInstallation original, IGame game)
    {
        var location = original.LocatorResult;
        return new GameInstallation(new GameLocatorResult
        {
            Game = game,
            Path = location.Path,
            Store = location.Store,
            StoreIdentifier = location.StoreIdentifier,
            LocatorIds = location.LocatorIds,
            Locator = location.Locator,
        }, original.Locations);
    }

    private static async Task Idle() =>
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    private static async Task WaitForImage(Image image)
    {
        if (image.Source != null) return;
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Ready(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Image.SourceProperty && image.Source != null) loaded.TrySetResult();
        }

        image.PropertyChanged += Ready;
        try
        {
            await loaded.Task.WaitAsync(Timeout);
        }
        finally
        {
            image.PropertyChanged -= Ready;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LateArtworkStaysWithItsOwnerAndCanBeShownOnReturn(bool miniature, bool clear)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var installed = services.GetRequiredService<IGameRegistry>().LocateGameInstallations().First();
            var asset = new DelayedImage(miniature ? installed.Game.IconImage : installed.Game.TileImage);
            IGame previous = new DelayedGame(services, asset);
            using var oldAction = ReactiveCommand.Create(() => { });
            using var nextAction = ReactiveCommand.Create(() => { });
            Control card;
            Action<int> select;
            if (miniature)
            {
                var a = services.GetRequiredService<IMiniGameWidgetViewModel>();
                a.Name = previous.DisplayName;
                a.Game = previous;
                a.LocateFolderCommand = oldAction;
                var b = services.GetRequiredService<IMiniGameWidgetViewModel>();
                b.Name = installed.Game.DisplayName;
                b.Game = installed.GetGame();
                b.LocateFolderCommand = nextAction;
                var view = new MiniGameWidget();
                card = view;
                select = id => view.ViewModel = id switch { 1 => a, 2 => b, _ => null };
            }
            else
            {
                var a = services.GetRequiredService<IGameWidgetViewModel>();
                a.Installation = TestInstallation(installed, previous);
                a.AddGameCommand = oldAction;
                var b = services.GetRequiredService<IGameWidgetViewModel>();
                b.Installation = installed;
                b.AddGameCommand = nextAction;
                var view = new GameWidget();
                card = view;
                select = id => view.ViewModel = id switch { 1 => a, 2 => b, _ => null };
            }

            var image = card.FindControl<Image>("GameImage")!;
            var action = card.FindControl<Button>(miniature ? "ButtonGameNotFound" : "AddGameButton")!;
            var window = new Window { ShowActivated = false, Width = 640, Height = 520, Content = card };
            try
            {
                select(1);
                Assert.False(action.IsEffectivelyEnabled);
                window.Show();
                await asset.Reading.Task.WaitAsync(Timeout);
                await Idle();
                Assert.True(card.IsLoaded);
                Assert.Same(oldAction, action.Command);
                Assert.Null(image.Source);

                select(clear ? 0 : 2);
                if (!clear) await WaitForImage(image);
                var expected = image.Source;
                Assert.Equal(clear, expected == null);
                Assert.Same(clear ? null : nextAction, action.Command);
                Assert.Equal(!clear, action.IsEffectivelyEnabled);
                asset.Release.TrySetResult();
                await asset.Consumed.Task.WaitAsync(Timeout);
                await Idle();
                Assert.Same(expected, image.Source);
                Assert.Same(clear ? null : nextAction, action.Command);

                select(0);
                Assert.Null(image.Source);
                Assert.Null(action.Command);
                Assert.False(action.IsEffectivelyEnabled);
                select(1);
                await WaitForImage(image);
                Assert.NotNull(image.Source);
                Assert.NotSame(expected, image.Source);
                Assert.Same(oldAction, action.Command);
                Assert.True(action.IsEffectivelyEnabled);

                var returned = image.Source;
                window.Content = null;
                await Idle();
                Assert.False(card.IsLoaded);
                Assert.False(action.IsEffectivelyEnabled);
                Assert.Null(action.Command);
                window.Content = card;
                await Idle();
                Assert.True(card.IsLoaded);
                Assert.Same(returned, image.Source);
                Assert.Same(oldAction, action.Command);
                Assert.True(action.IsEffectivelyEnabled);
            }
            finally
            {
                asset.Release.TrySetResult();
                window.Close();
            }
        });
    }
}
