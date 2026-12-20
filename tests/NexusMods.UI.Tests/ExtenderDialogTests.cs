using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Dialog;
using NexusMods.App.UI.Dialog.Enums;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.App.UI.Windows;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.UI.Sdk.Dialog;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ExtenderDialogTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task MismatchedEditionNeedsConfirmationAndOnlyExplicitNavigationOpensThePublisher()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        var root = Directory.CreateTempSubdirectory("nma2-extender-");
        try
        {
            var path = services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(root.FullName);
            var game = services.GetRequiredService<NexusMods.Games.CreationEngine.SkyrimSE.SkyrimSE>();
            var installation = new GameInstallation(new GameLocatorResult
            {
                Game = game,
                Path = path,
                Store = GameStore.XboxGamePass,
                StoreIdentifier = "test",
                LocatorIds = [],
                Locator = Substitute.For<IGameLocator>(),
            }, GameLocations.Create(ImmutableDictionary<LocationId, AbsolutePath>.Empty.Add(LocationId.Game, path)));
            var windows = Substitute.For<IWindowManager>();
            var browser = Substitute.For<IOSInterop>();
            await using var context = new ServiceCollection().AddSingleton(windows).AddSingleton(browser).BuildServiceProvider();
            var choice = ButtonDefinitionId.Cancel;
            windows.ShowDialog(Arg.Any<IDialog>(), DialogWindowType.Modal)
                .Returns(_ => Task.FromResult(new StandardDialogResult { ButtonId = choice }));

            Assert.True(await ExtenderReview.ShowAsync(context, installation, launching: true));
            await windows.DidNotReceive().ShowDialog(Arg.Any<IDialog>(), Arg.Any<DialogWindowType>());
            await (path / "skse64_loader.exe").WriteAllTextAsync("test");
            Assert.False(await ExtenderReview.ShowAsync(context, installation, launching: true));
            choice = ButtonDefinitionId.Accept;
            Assert.True(await ExtenderReview.ShowAsync(context, installation, launching: true));
            browser.DidNotReceive().OpenUri(Arg.Any<Uri>());
            choice = ButtonDefinitionId.From("extender-source");
            Assert.False(await ExtenderReview.ShowAsync(context, installation, launching: false));
            browser.Received(1).OpenUri(new Uri("https://skse.silverlock.org/"));
            await windows.Received(3).ShowDialog(Arg.Any<IDialog>(), DialogWindowType.Modal);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
