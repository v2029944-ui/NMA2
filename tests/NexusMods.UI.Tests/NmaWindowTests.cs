using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Sdk.Games;
using NexusMods.Games.StardewValley;
using NexusMods.Paths;
using NexusMods.StandardGameLocators.TestHelpers;
using Avalonia.Controls;
using Avalonia.Interactivity;
using NexusMods.App.UI.Workbench;
using NexusMods.App.UI.Windows;
using Avalonia.Headless;
using Avalonia.Threading;
using FluentAssertions;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

public class NmaWindowTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task MainWindowStartsWithLocalWorkbench()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            UiText.MyProfiles.Should().Be("Мои профили");
            host.Window.IsVisible.Should().BeTrue();
            host.Window.Title.Should().Be("NMA2");
            var workshop = host.Window.FindControl<WorkbenchView>("Workshop")!;
            workshop.IsVisible.Should().BeTrue();
            workshop.FindControl<TextBlock>("PageHeading")!.Bounds.Height.Should().BeGreaterThan(31);
            Capture(host.Window, "startup");
        }, DispatcherPriority.Background);

        var root = Directory.CreateTempSubdirectory("nma2-ui-");
        try
        {
            var a = MakeArchive(root, "Осенние текстуры", "red", "Author.Autumn");
            var b = MakeArchive(root, "Ночной город", "blue", "Author.City");
            var c = MakeArchive(root, "Детализация", "green", "Author.Detail");
            await WindowHost.OnUi(async () =>
            {
                var window = host.Window;
                var workshop = window.FindControl<WorkbenchView>("Workshop")!;
                void Click(string id) => workshop.FindControl<Button>(id)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await workshop.AddArchivesAsync([a, b, c]);
                await Frame(window, "report");
                var results = workshop.FindControl<ListBox>("ReportList")!;
                results.ItemCount.Should().Be(3);
                results.Items.OfType<FindingRow>().Single(row => row.Kind == "dependency")
                    .Details.Should().Contain("Осенние текстуры.zip").And.Contain("Ночной город.zip").And.Contain("Детализация.zip");
                Click("ConflictFilter");
                results.ItemCount.Should().Be(1);
                Click("DuplicateFilter");
                results.ItemCount.Should().Be(1);
                Click("AllFilter");
                var query = workshop.FindControl<TextBox>("SearchBox")!;
                query.Text = "textures";
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                results.ItemCount.Should().Be(1);
                query.Text = "";
                Click("DownButton");
                workshop.FindControl<ListBox>("QueueList")!.SelectedIndex.Should().Be(1);
                window.Width = 940;
                window.Height = 620;
                await Frame(window, "compact");
                Click("NavCheckpoints");
                await Frame(window, "points");
                Click("NavAbout");
                await Frame(window, "about");
                window.Width = 1280;
                window.Height = 780;
                Click("NavGames");
                await Frame(window, "games");
                workshop.IsVisible.Should().BeFalse();
                window.FindControl<Button>("ReturnToWorkshop")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                workshop.IsVisible.Should().BeTrue();
                Click("NavArchiveCheck");
                Click("ClearButton");
                workshop.FindControl<ScrollViewer>("EmptyView")!.IsVisible.Should().BeTrue();
                Click("NavSettings");
                await Frame(window, "settings");
                workshop.IsVisible.Should().BeFalse();
            }).WaitAsync(TimeSpan.FromSeconds(45));
            await VerifyProfileActions(host.Window, root).WaitAsync(TimeSpan.FromSeconds(60));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RememberingAFolderOnlyRegistersTheChosenGame()
    {
        var manual = services.GetRequiredService<IManualGameFolders>();
        var registry = services.GetRequiredService<IGameRegistry>();
        var game = services.GetServices<IGameData>().Single(g => g.GameId == StardewValley.GameId);
        var fs = services.GetRequiredService<IFileSystem>();
        var temp = Directory.CreateTempSubdirectory("Ручной выбор ");
        var folder = fs.FromUnsanitizedFullPath(temp.FullName);
        try
        {
            var invalid = await manual.RememberAsync(game, folder);
            invalid.Status.Should().Be(GameFolderStatus.Invalid);
            invalid.ExpectedFile.Should().NotBeEmpty();
            var primary = folder.Combine(invalid.ExpectedFile);
            primary.InFolder(folder).Should().BeTrue();
            primary.Parent.CreateDirectory();
            await primary.WriteAllTextAsync("fixture only");
            var attempts = await Task.WhenAll(manual.RememberAsync(game, folder), manual.RememberAsync(game, folder));
            attempts.Select(r => r.Status).Should().BeEquivalentTo([GameFolderStatus.Saved, GameFolderStatus.AlreadyKnown]);

            registry.ClearCache();
            var saved = registry.LocateGameInstallations().Single(i => i.Game.GameId == game.GameId);
            saved.LocatorResult.Path.Should().Be(folder);
            saved.LocatorResult.Store.Should().Be(GameStore.ManuallyAdded);
            registry.TryGetMetadata(saved, out _).Should().BeFalse();
            var manager = services.GetRequiredService<ILoadoutManager>();
            var first = await manager.ManageInstallation(saved);
            (await manual.ForgetAsync(saved)).Status.Should().Be(GameFolderStatus.Forgotten);
            registry.LocateGameInstallations().Should().NotContain(i => i.Game.GameId == game.GameId);
            (await primary.ReadAllTextAsync()).Should().Be("fixture only");

            var other = folder.Combine("Другая копия");
            var otherFile = other.Combine(invalid.ExpectedFile);
            otherFile.Parent.CreateDirectory();
            await otherFile.WriteAllTextAsync("second fixture");
            (await manual.RememberAsync(game, other)).Status.Should().Be(GameFolderStatus.Saved);
            var second = registry.LocateGameInstallations().Single(i => i.Game.GameId == game.GameId);
            registry.TryGetMetadata(second, out _).Should().BeFalse();
            var secondMetadata = await manager.ManageInstallation(second);
            secondMetadata.Id.Should().NotBe(first.Id);
            secondMetadata.Path.Should().Be(other.ToString());
            otherFile.Delete();
            var index = () => second.GetGame().Synchronizer.ReindexState(second);
            await index.Should().ThrowAsync<DirectoryNotFoundException>().WithMessage(UiText.ManualGameUnavailable);
            (await manual.ForgetAsync(second)).Status.Should().Be(GameFolderStatus.Forgotten);
        }
        finally { temp.Delete(recursive: true); }
    }

    private async Task VerifyProfileActions(MainWindow window, DirectoryInfo root)
    {
        var installation = services.GetRequiredService<IGameRegistry>().LocateGameInstallations().Single(g =>
            g.LocatorResult.Locator is UniversalStubbedGameLocator<Cyberpunk2077Game>);
        installation.LocatorResult.Store.Should().Be(GameStore.ManuallyAdded);
        installation.LocatorResult.LocatorIds.Should().BeEmpty();
        installation.Locations.GetTopLevelLocations().Select(pair => pair.Value.ToString())
            .Should().OnlyContain(path => path.StartsWith(AppContext.BaseDirectory.Replace('\\', '/')));
        var manager = services.GetRequiredService<ILoadoutManager>();
        var source = await manager.CreateLoadout(installation, "Ночной город");
        var archive = Path.Combine(root.FullName, "Городские огни.zip");
        const string mod = "archive/pc/mod/city_lights.archive";
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(zip.CreateEntry(mod).Open());
            writer.Write("Artificial mod for a stub game");
        }

        await WindowHost.OnUi(async () =>
        {
            var workshop = window.FindControl<WorkbenchView>("Workshop")!;
            T View<T>(string name) where T : Control => workshop.FindControl<T>(name)!;
            void Click(string id)
            {
                var button = View<Button>(id);
                button.IsEffectivelyEnabled.Should().BeTrue(id);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            void ReturnToWorkbench()
            {
                window.FindControl<Button>("ReturnToWorkshop")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                workshop.IsVisible.Should().BeTrue();
            }
            async Task WaitForCompletion(string expected)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                while (View<Grid>("BusyPanel").IsVisible) await Task.Delay(15, timeout.Token);
                View<TextBlock>("Notice").Text.Should().Be(expected);
            }

            ReturnToWorkbench();
            window.Width = 1100;
            window.Height = 700;
            var profiles = View<ComboBox>("ProfilePicker");
            var points = View<ListBox>("PointList");
            profiles.IsVisible.Should().BeTrue();
            profiles.SelectedItem = profiles.Items.OfType<ProfileOption>().Single(p => p.Id == source.LoadoutId);
            var initialCount = profiles.ItemCount;
            Click("NavCheckpoints");
            View<TextBox>("PointName").Text = "Перед установкой";
            Click("CreatePointButton");
            await WaitForCompletion(UiText.PointSaved);
            points.ItemCount.Should().Be(1);
            profiles.ItemCount.Should().Be(initialCount);
            await Frame(window, "saved-point");
            Click("RestorePointButton");
            View<Border>("ConfirmPanel").IsVisible.Should().BeTrue();
            Click("ConfirmCancel");
            profiles.ItemCount.Should().Be(initialCount);
            Click("RestorePointButton");
            View<TextBox>("ConfirmName").Text = "Тест восстановления";
            Click("ConfirmButton");
            await WaitForCompletion(UiText.PointRestored);
            profiles.ItemCount.Should().Be(initialCount + 1);
            ((ProfileOption)profiles.SelectedItem!).Name.Should().Be("Тест восстановления");
            Click("DeletePointButton");
            Click("ConfirmButton");
            await WaitForCompletion(UiText.PointDeleted);
            points.ItemCount.Should().Be(0);
            Click("NavArchiveCheck");
            await workshop.AddArchivesAsync([archive]);
            Click("ImportButton");
            View<TextBox>("ConfirmName").Text = "Огни города";
            await Frame(window, "confirm-import");
            Click("ConfirmButton");
            await WaitForCompletion(UiText.ImportReady);
            profiles.ItemCount.Should().Be(initialCount + 2);
            var copy = (ProfileOption)profiles.SelectedItem!;
            copy.Name.Should().Be("Огни города");
            copy.Id.Should().NotBe(source.LoadoutId);
            installation.LocatorResult.Path.Combine(mod).FileExists.Should().BeFalse();
            await Frame(window, "imported");

            Click("NavCheckpoints");
            View<TextBox>("PointName").Text = "После установки мода";
            Click("CreatePointButton");
            await WaitForCompletion(UiText.PointSaved);
            async Task WaitForComparison()
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (View<TextBlock>("PointSummary").Text == UiText.PointRead) await Task.Delay(20, timeout.Token);
                View<TextBlock>("PointSummary").Text.Should().NotBe(UiText.PointReadFailed);
            }
            var groups = View<ListBox>("PointGroups");
            await WaitForComparison();
            groups.ItemCount.Should().BeGreaterThan(0);
            View<CheckBox>("PointOnlyChanges").IsChecked = true;
            groups.ItemCount.Should().Be(0);
            profiles.SelectedItem = profiles.Items.OfType<ProfileOption>().Single(p => p.Id == source.LoadoutId);
            await WaitForComparison();
            groups.Items.OfType<GroupDifference>().Should().Contain(x => x.Description.Contains(UiText.PointSnapshotOnly));
            await Frame(window, "compared");
            profiles.SelectedItem = profiles.Items.OfType<ProfileOption>().Single(p => p.Id == copy.Id);
            await WaitForComparison();
            groups.ItemCount.Should().Be(0);
            Click("DeletePointButton");
            Click("ConfirmButton");
            await WaitForCompletion(UiText.PointDeleted);
            foreach (var page in new[] { "NavOpenMods", "NavLibrary", "NavModRules", "NavChanges", "NavHealthChecks" })
            {
                Click(page);
                await Frame(window, page);
                workshop.IsVisible.Should().BeFalse(page);
                ReturnToWorkbench();
                ((ProfileOption)profiles.SelectedItem!).Id.Should().Be(copy.Id);
            }
        });
    }

    private static string MakeArchive(DirectoryInfo root, string name, string contents, string mod)
    {
        var path = Path.Combine(root.FullName, name + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string file, string data)
        {
            using var writer = new StreamWriter(zip.CreateEntry(file).Open());
            writer.Write(data);
        }
        Add("textures/city/trees.png", contents);
        Add("data/readme.txt", "same");
        Add(mod + "/manifest.json", $$"""
            {"Name":"{{name}}","UniqueID":"{{mod}}","Version":"1.0.0","Dependencies":[{"UniqueID":"Pathoschild.ContentPatcher","MinimumVersion":"2.0.0"}]}
            """);
        return path;
    }

    private static async Task Frame(MainWindow host, string name)
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        // Let the cross-fade between native manager pages complete before capturing.
        await Task.Delay(310);
        host.UpdateLayout();
        Capture(host, name);
    }

    private static void Capture(Window window, string name)
    {
        var target = Environment.GetEnvironmentVariable("NMA2_SCREENSHOTS");
        if (string.IsNullOrEmpty(target)) return;
        Directory.CreateDirectory(target);
        using var bitmap = window.CaptureRenderedFrame();
        bitmap.Should().NotBeNull();
        bitmap!.Save(Path.Combine(target, name + ".png"));
    }
}
