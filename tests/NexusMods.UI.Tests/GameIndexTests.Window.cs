using Avalonia.Controls;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

public sealed partial class GameIndexTests
{
    [Collection("NMA2 batch database")]
    public sealed class ReviewWindow(AvaloniaApp app)
    {
        [Fact]
        public async Task AChangedFileClearsStoreConfirmationAndRequiresAFreshPreview()
        {
            await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
            await using var services = Open();
            var game = NmaFixture.Game(services);
            var file = game.Locations[LocationId.Game].Path / "game.dat";
            await file.WriteAllBytesAsync("original"u8.ToArray());
            var manager = services.GetRequiredService<ILoadoutManager>();
            var profile = await manager.CreateLoadout(game, "Test");
            await manager.DeactivateCurrentLoadout(game);
            var hashes = Assert.IsType<IndexHashes>(services.GetRequiredService<IFileHashesService>());
            hashes.Files = [ManifestFile("game.dat", "original")];
            var sync = Synchronizer(game);

            await WindowHost.OnUi(async () =>
            {
                var dialog = new GameIndexDialog(sync, profile.LoadoutId);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var verify = dialog.FindControl<CheckBox>("Verified")!;
                var apply = dialog.FindControl<Button>("Confirm")!;
                var refresh = dialog.FindControl<Button>("Rescan")!;
                var message = dialog.FindControl<TextBlock>("Message")!;
                var entries = dialog.FindControl<ListBox>("Entries")!;
                static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                async Task WaitFor(string result)
                {
                    while (!refresh.IsEnabled || !string.Equals(message.Text, result, StringComparison.Ordinal))
                        await Task.Delay(20, timeout.Token);
                }

                try
                {
                    dialog.Show(host.Window);
                    await WaitFor(UiText.GameReviewIndexReady);
                    Assert.Contains(UiText.GameReviewIndexManifest, Assert.Single(entries.Items.OfType<string>()));
                    Assert.True(verify.IsVisible);
                    Assert.False(apply.IsEnabled);
                    verify.IsChecked = true;
                    Assert.True(apply.IsEnabled);
                    await file.WriteAllBytesAsync("modified"u8.ToArray());
                    Click(apply);
                    await WaitFor(UiText.GameReviewIndexStale);
                    Assert.False(apply.IsEnabled);
                    Assert.False(verify.IsChecked);
                    Assert.Empty(entries.Items);
                    Click(refresh);
                    await WaitFor(UiText.GameReviewIndexBlocked);
                    Assert.Contains(UiText.GameReviewIndexUnknown, Assert.Single(entries.Items.OfType<string>()));
                    Assert.False(verify.IsVisible);
                    Assert.Equal("modified", await file.ReadAllTextAsync());

                    await file.WriteAllBytesAsync("original"u8.ToArray());
                    Click(refresh);
                    await WaitFor(UiText.GameReviewIndexReady);
                    Assert.False(apply.IsEnabled);
                    verify.IsChecked = true;
                    Click(apply);
                    await WaitFor(UiText.GameReviewIndexSuccess);
                    Assert.False(apply.IsEnabled);
                    Assert.Equal("original", await file.ReadAllTextAsync());
                }
                finally { dialog.Close(); }
            });
        }
    }
}
