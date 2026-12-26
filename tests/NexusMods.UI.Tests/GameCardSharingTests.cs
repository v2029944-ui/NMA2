using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.App.UI.Controls.MiniGameWidget.Standard;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Localization;
using NexusMods.StandardGameLocators.TestHelpers.StubbedGames;
using NexusMods.UI.Tests.Framework;
using ReactiveUI;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GameCardSharingTests(AvaloniaApp app, IServiceProvider services)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private sealed class CountedGame(IServiceProvider provider, bool failFirst = false)
        : StubbedGame(provider), IGameData, IStreamFactory
    {
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);
        public readonly TaskCompletionSource Reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IStreamFactory IGameData.IconImage => this;
        public RelativePath FileName => IconImage.FileName;

        public async ValueTask<Stream> GetStreamAsync()
        {
            var attempt = Interlocked.Increment(ref _reads);
            Reading.TrySetResult();
            await Release.Task.WaitAsync(Timeout);
            if (failFirst && attempt == 1) throw new IOException("Synthetic image failure");
            const string pixel = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAEElEQVR4AQEFAPr/AF+EuP8FfAKb5shXEgAAAABJRU5ErkJggg==";
            return new MemoryStream(Convert.FromBase64String(pixel), writable: false);
        }
    }

    private static MiniGameWidgetViewModel Model(CountedGame game) =>
        new(NullLogger<MiniGameWidgetViewModel>.Instance) { Game = game, Name = "Example" };

    private static async Task Idle() =>
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    [Fact]
    public async Task ClosingOneReaderPreservesSharedArtworkAndStopsItsNotifications()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var game = new CountedGame(services);
            var detached = Model(game);
            var other = Model(game);
            var events = 0;
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            detached.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(detached.Image)) events++;
            };
            other.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(other.Image) && other.Image != null) ready.TrySetResult();
            };

            Assert.Null(detached.Image);
            Assert.Null(other.Image);
            Assert.Equal(0, game.Reads);
            using (other.Activator.Activate())
            {
                using (detached.Activator.Activate())
                {
                    await game.Reading.Task.WaitAsync(Timeout);
                    Assert.Equal(1, game.Reads);
                }

                var before = events;
                var inactive = new CountedGame(services);
                detached.Game = inactive;
                game.Release.TrySetResult();
                await ready.Task.WaitAsync(Timeout);
                await Idle();
                Assert.Equal(before, events);
                Assert.Equal(0, inactive.Reads);
                Assert.Null(detached.Image);
                Assert.NotNull(other.Image);
                detached.Game = game;
                Assert.Equal(before, events);
                using (detached.Activator.Activate())
                {
                    for (var i = 0; i < 32; i++) Assert.Same(other.Image, detached.Image);
                }

                Assert.Equal(1, game.Reads);
            }
        });
    }

    [Fact]
    public async Task FailedImageIsRetriedOnReactivationAndNeverByLayout()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var game = new CountedGame(services, failFirst: true);
            var card = Model(game);
            var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            card.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(card.Image) || !game.Release.Task.IsCompleted) return;
                if (card.Image == null) failed.TrySetResult();
                else ready.TrySetResult();
            };

            using (card.Activator.Activate())
            {
                await game.Reading.Task.WaitAsync(Timeout);
                game.Release.TrySetResult();
                await failed.Task.WaitAsync(Timeout);
                await Idle();
                for (var i = 0; i < 32; i++) Assert.Null(card.Image);
                Assert.Equal(1, game.Reads);
            }

            using (card.Activator.Activate())
            {
                await ready.Task.WaitAsync(Timeout);
                Assert.NotNull(card.Image);
                Assert.Equal(2, game.Reads);
            }

            using (card.Activator.Activate())
            {
                Assert.NotNull(card.Image);
                Assert.Equal(2, game.Reads);
            }
        });
    }

    [Theory]
    [InlineData(125)]
    [InlineData(200)]
    public async Task LargeRussianLabelRetainsItsFullAccessibleNameAndClearsTheAction(int percent)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var game = new CountedGame(services);
            game.Release.TrySetResult();
            using var locate = ReactiveCommand.Create(() => { });
            var model = Model(game);
            model.Name = "Очень длинное название игры с дополнениями и расширением";
            model.LocateFolderCommand = locate;
            var card = new MiniGameWidget { ViewModel = model };
            var name = card.FindControl<TextBlock>("NameTextBlock")!;
            var action = card.FindControl<Button>("ButtonGameNotFound")!;
            name.FontSize = 24;
            var scale = percent / 100.0;
            var window = new Window
            {
                ShowActivated = false,
                Width = 800,
                Height = 720,
                Content = new LayoutTransformControl { LayoutTransform = new ScaleTransform(scale, scale), Child = card },
            };
            try
            {
                window.Show();
                await Idle();
                window.UpdateLayout();
                Assert.True(card.IsLoaded);
                Assert.Equal(model.Name, name.Text);
                Assert.Equal(model.Name, ToolTip.GetTip(name));
                Assert.Equal($"{UiText.LocateGameFolder} · {model.Name}", AutomationProperties.GetName(action));
                Assert.Contains(name.TextLayout.TextLines, line => line.HasCollapsed);
                var end = name.TranslatePoint(new Point(0, name.Bounds.Height), window)!.Value;
                var start = action.TranslatePoint(default, window)!.Value;
                Assert.True(end.Y <= start.Y);
                Assert.True(action.IsEffectivelyEnabled);
                Assert.Same(locate, action.Command);
                model.Game = null;
                await Idle();
                Assert.Null(card.FindControl<Image>("GameImage")!.Source);
                Assert.Null(name.Text);
                Assert.Equal(UiText.LocateGameFolder, AutomationProperties.GetName(action));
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
