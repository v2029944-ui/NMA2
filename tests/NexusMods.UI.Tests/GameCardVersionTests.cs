using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.App.UI.Controls.GameWidget;
using NexusMods.App.UI.Resources;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Localization;
using NexusMods.StandardGameLocators.TestHelpers;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GameCardVersionTests(AvaloniaApp app, IServiceProvider services)
{
    private sealed class DelayedHashes(IServiceProvider provider, IFileStore store, TemporaryFileManager manager, IConnection connection)
        : StubbedFileHasherService(provider, store, manager), IFileHashesService
    {
        private int _requests;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new();
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        async ValueTask<IDb> IFileHashesService.GetFileHashesDb()
        {
            if (Interlocked.Increment(ref _requests) == 1)
            {
                Started.SetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(15));
                Finished.SetResult();
            }

            return connection.Db;
        }

        bool IFileHashesService.TryGetVanityVersion(LocatorIdsWithGameStore ids, out VanityVersion version)
        {
            var value = ids.LocatorIds.Single().Value;
            version = VanityVersion.From(value);
            return value != "unknown";
        }
    }

    private static GameInstallation WithVersion(GameInstallation source, string version)
    {
        var location = source.LocatorResult;
        return new GameInstallation(new GameLocatorResult
        {
            Game = location.Game,
            Path = location.Path,
            Store = location.Store,
            StoreIdentifier = location.StoreIdentifier,
            LocatorIds = [LocatorId.From(version)],
            Locator = location.Locator,
        }, source.Locations);
    }

    private static async Task Idle() =>
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

    [Theory]
    [InlineData("2.0.0")]
    [InlineData("unknown")]
    [InlineData(null)]
    public async Task LateVersionNeverReplacesTheCurrentResult(string? current)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var source = services.GetRequiredService<IGameRegistry>().LocateGameInstallations().First();
            var hashes = ActivatorUtilities.CreateInstance<DelayedHashes>(services);
            var model = ActivatorUtilities.CreateInstance<GameWidgetViewModel>(services, hashes);
            model.Installation = WithVersion(source, "1.0.0");
            var card = new GameWidget { ViewModel = model };
            var label = card.FindControl<TextBlock>("VersionTextBlock")!;
            var window = new Window { ShowActivated = false, Content = card, Width = 640, Height = 520 };
            try
            {
                window.Show();
                await hashes.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                model.Installation = current == null ? null : WithVersion(source, current);
                var expected = current switch
                {
                    null => "",
                    "unknown" => Language.GameWidget_VersionUnknown,
                    _ => string.Format(UiText.VersionOf, current),
                };
                await Idle();
                Assert.Equal(expected, model.Version);
                Assert.Equal(expected, label.Text ?? "");
                hashes.Release.SetResult();
                await hashes.Finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await Idle();
                Assert.Equal(expected, model.Version);
                Assert.Equal(expected, label.Text ?? "");
            }
            finally
            {
                hashes.Release.TrySetResult();
                window.Close();
            }
        });
    }
}
