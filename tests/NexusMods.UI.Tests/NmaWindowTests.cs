using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Sdk.Games;
using NexusMods.Games.StardewValley;
using NexusMods.Paths;
using NexusMods.StandardGameLocators.TestHelpers;
using Avalonia;
using Avalonia.Input;
using Avalonia.Controls;
using Avalonia.Interactivity;
using NexusMods.App.UI.Workbench;
using NexusMods.App.UI.Windows;
using Avalonia.Headless;
using Avalonia.VisualTree;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using Avalonia.Threading;
using FluentAssertions;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.NexusModsApi;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

public class NmaWindowTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task AccountTabVerifiesUserWithoutSavingOrOpeningExternalApps()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            var workshop = window.FindControl<WorkbenchView>("Workshop")!;
            T View<T>(string name) where T : Control => workshop.FindControl<T>(name)!;
            void Click(string name) => View<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            async Task Wait()
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                while (View<Grid>("BusyPanel").IsVisible) await Task.Delay(20, limit.Token);
            }

            var http = services.GetRequiredService<NexusAccountTests.FixtureHandler>();
            var previous = http.Mode;
            try
            {
                window.Width = 1280;
                window.Height = 840;
                Click("NavAccount");
                await Frame(window, "account");
                View<ScrollViewer>("AccountView").IsVisible.Should().BeTrue();
                View<CheckBox>("AutoRemoveSwitch").IsChecked.Should().BeTrue();
                var keep = View<CheckBox>("RollbackSwitch");
                var repeat = View<CheckBox>("RepeatOptionsSwitch");
                keep.IsChecked.Should().BeFalse();
                repeat.IsChecked.Should().BeTrue();
                keep.IsChecked = true;
                repeat.IsChecked = false;
                UpdateSettings.For(services).Current.KeepRollback.Should().BeTrue();
                UpdateSettings.For(services).Current.AskForComponents.Should().BeTrue();
                keep.IsChecked = false;
                repeat.IsChecked = true;
                View<CheckBox>("SnapshotSwitch").IsChecked.Should().BeFalse();
                var choices = View<ComboBox>("CheckInterval");
                choices.SelectedItem.Should().Be(UiText.AccountEverySix);
                choices.SelectedIndex = 1;
                UpdateSettings.For(services).Current.CheckHours.Should().Be(1);
                choices.SelectedIndex = 2;
                View<CheckBox>("SnapshotSwitch").IsChecked = true;
                UpdateSettings.For(services).Current.Should().Be(new UpdatePreferences(true, true, 6));
                View<CheckBox>("SnapshotSwitch").IsChecked = false;
                choices.SelectedIndex = 0;
                choices.SelectedItem.Should().Be(UiText.AccountChecksOff);
                var key = View<TextBox>("PersonalKey");
                key.PasswordChar.Should().NotBe(default(char));
                key.IsUndoEnabled.Should().BeFalse();
                key.Text = "fixture-not-a-key";
                http.Mode = "bad";
                Click("ConnectKeyButton");
                await Wait();
                key.Text.Should().BeNullOrEmpty();
                View<TextBlock>("Notice").Text.Should().Be(UiText.AccountInvalid);
                http.Mode = "desktop";
                key.Text = "another-simulation";
                Click("ConnectKeyButton");
                await Wait();
                View<TextBlock>("AccountPlan").Text.Should().Be("Premium");
                View<TextBlock>("AccountName").Text.Should().Be("Aurora");
                View<TextBlock>("LastVersionCheck").IsVisible.Should().BeFalse();
                View<StackPanel>("AccountEntry").IsVisible.Should().BeFalse();
                await Frame(window, "account-connected");

                // Simulate closing while the update server is still waiting to send its first byte.
                await AddUpdatePageAsync(services.GetRequiredService<IConnection>(), 98532);
                var initialChecks = http.UpdateChecks;
                var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                http.AllowUpdateResponse = pending.Task;
                choices.SelectedIndex = 2;
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6)))
                    while (Volatile.Read(ref http.UpdateChecks) == initialChecks) await Task.Delay(20, timeout.Token);
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                workshop.DeferCloseIfBusy(() => closed.SetResult()).Should().BeTrue();
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                pending.Task.IsCompleted.Should().BeFalse();
                workshop.DeferCloseIfBusy(() => throw new InvalidOperationException()).Should().BeFalse();
                View<TextBlock>("LastVersionCheck").Text.Should().NotBe(UiText.AccountCheckError);
                choices.SelectedIndex = 0;
                http.AllowUpdateResponse = Task.CompletedTask;
                Click("LogoutButton");
                await Wait();
                View<TextBlock>("AccountPlan").Text.Should().Be(UiText.AccountOffline);
                http.Mode = "free";
                key.Text = "free-simulation";
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Click("ConnectKeyButton");
                await Wait();
                View<TextBlock>("AccountPlan").Text.Should().Be("Free");
                View<TextBlock>("PlanDescription").Text.Should().Be(UiText.AccountFreeInfo);
                key.Text.Should().BeNullOrEmpty();
                await Frame(window, "account-free");
                Click("LogoutButton");
                await Wait();
                View<CheckBox>("RememberAccount").IsChecked.Should().BeFalse();
                View<Expander>("OAuthExpander").IsExpanded = true;
                View<SelectableTextBlock>("OAuthCallback").Text.Should().Be("nxm://oauth/callback");
                View<Border>("NoticePanel").IsVisible = false;
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                View<ScrollViewer>("AccountView").Offset = new Avalonia.Vector(0, 292);
                await Frame(window, "oauth-setup");
                View<TextBox>("OAuthId").Text = "nma2-fixture-client";
                Click("SaveClientButton");
                View<Button>("SignInBrowserButton").IsEffectivelyVisible.Should().BeTrue();
                var browser = services.GetRequiredService<NexusUpdateFlowTests.Browser>();
                var handler = ActivatorUtilities.CreateInstance<NexusMods.CLI.Types.IpcHandlers.NxmIpcProtocolHandler>(services);
                var approved = false;
                browser.Open = uri =>
                {
                    uri.Host.Should().Be("users.nexusmods.com");
                    var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
                    query["client_id"].Should().Be("nma2-fixture-client");
                    query["redirect_uri"].Should().Be("nxm://oauth/callback");
                    var answer = approved ? "code=fixture" : "error=access_denied";
                    handler.Handle($"nxm://oauth/callback?state={query["state"]}&{answer}", default)
                        .GetAwaiter().GetResult();
                };
                var exchanges = http.RefreshCount;
                Click("SignInBrowserButton");
                await Wait();
                View<TextBlock>("Notice").Text.Should().Be(UiText.ROAuthDenied);
                http.RefreshCount.Should().Be(exchanges);
                approved = true;
                Click("SignInBrowserButton");
                await Wait();
                http.RefreshCount.Should().Be(exchanges + 1);
                View<TextBlock>("AccountName").Text.Should().Be("Browser example");
                View<TextBlock>("AccountPlan").Text.Should().Be("Premium");
                View<TextBlock>("AccountMethod").Text.Should().Contain(UiText.AccountViaOAuth);
                await Frame(window, "oauth-fixture");
                Click("LogoutButton");
                await Wait();
                browser.Open = null;
                View<TextBox>("OAuthId").Text = "";
                Click("SaveClientButton");
                key.Text = "leave-this-view";
                Click("NavArchiveCheck");
                key.Text.Should().BeNullOrEmpty();
                window.Width = 940;
                window.Height = 620;
                Click("ProfileAccountLink");
                await Frame(window, "account-compact");
                Grid.GetRow(View<StackPanel>("UpdateColumn")).Should().Be(1);
            }
            finally
            {
                http.Mode = previous;
                http.AllowUpdateResponse = Task.CompletedTask;
                UpdateSettings.For(services).Write(new UpdatePreferences());
            }
        });
    }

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
                var copy = results.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CopyFindingButton" && b.IsEffectivelyVisible);
                copy.DataContext.Should().BeSameAs(results.SelectedItem);
                var selected = (FindingRow)results.SelectedItem!;
                results.GetVisualDescendants().OfType<TextBlock>().Where(b => ReferenceEquals(b.DataContext, selected) && b.IsEffectivelyVisible)
                    .Should().NotContain(b => b.Text == selected.Summary);
                var issue = FindingRow.Create(new Finding("error", "empty", "", [0], ""), [a]);
                issue.Label.Should().Contain("Осенние текстуры.zip");
                issue.Summary.Should().NotContain("Осенние текстуры.zip");
                issue.Details.Should().NotContain("Осенние текстуры.zip");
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
                window.FindControl<Button>("ReturnToWorkshop").Should().BeNull();
                window.FindControl<Button>("OpenModVersions").Should().BeNull();
                var item = window.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Name == "WorkshopItem" && b.IsEffectivelyVisible);
                var center = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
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
                window.KeyPressQwerty(PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Shift);
                window.KeyReleaseQwerty(PhysicalKey.M, RawInputModifiers.Control | RawInputModifiers.Shift);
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
                if (page == "NavLibrary")
                    window.GetVisualDescendants().OfType<Button>().Should().NotContain(b => b.Name == "Refresh" && b.IsEffectivelyVisible);
                ReturnToWorkbench();
                ((ProfileOption)profiles.SelectedItem!).Id.Should().Be(copy.Id);
            }

            var catalog = new VersionCatalog(services);
            var conn = services.GetRequiredService<IConnection>();
            var pictures = Enumerable.Range(0, 4).Select(VersionArt.FullCover).ToArray();
            if (Environment.GetEnvironmentVariable("NMA2_SCREENSHOTS") is { Length: > 0 } output)
                for (var i = 0; i < pictures.Length; i++) await File.WriteAllBytesAsync(Path.Combine(output, $"cover-{i}.png"), pictures[i]);
            var files = new[]
            {
                VersionCatalogTests.Archive(root, "NeonXL", "1.11.3", "neon", pictures[0]),
                VersionCatalogTests.Archive(root, "NeonXL", "1.11.4", "neon", pictures[0]),
                VersionCatalogTests.Archive(root, "После дождя", "2.0.0", "rain", pictures[1]),
                VersionCatalogTests.Archive(root, "После дождя", "2.1.0", "rain", pictures[1]),
                VersionCatalogTests.Archive(root, "Северное сияние", "3.8.0", "northern", pictures[2]),
                VersionCatalogTests.Archive(root, "Северное сияние", "3.8.2", "northern", pictures[2]),
                VersionCatalogTests.Archive(root, "Вечернее небо", "0.9.1", "sky", pictures[3]),
            };
            using (var zip = ZipFile.Open(files[0], ZipArchiveMode.Update))
            {
                using (var cityShot = zip.CreateEntry("Screenshots/City.png").Open()) cityShot.Write(pictures[1]);
                using (var duplicate = zip.CreateEntry("Preview_02.jpg").Open()) duplicate.Write(pictures[0]);
            }
            var added = await catalog.AddArchivesAsync(files, default);
            foreach (var entry in new[] { added[0], added[6], added[3] })
                await manager.InstallItem(LibraryItem.Load(conn.Db, entry.Id), copy.Id);

            async Task Ready()
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                while (View<Grid>("BusyPanel").IsVisible) await Task.Delay(15, timeout.Token);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            }
            var versions = View<ListBox>("VersionList");
            IEnumerable<VersionRow> Rows() => versions.Items.OfType<VersionRow>();
            void Action(string name)
            {
                var button = versions.GetVisualDescendants().OfType<Button>()
                    .First(b => b.Name == name && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            window.Width = 1280;
            window.Height = 800;
            Click("NavOpenMods");
            await Frame(window, "mod-update-grid");
            VersionLink? FindUpdate() => window.GetVisualDescendants().OfType<VersionLink>().SingleOrDefault(x =>
                x.IsEffectivelyVisible && x.GetVisualDescendants().OfType<TextBlock>().Any(b => b.Text == "1.11.4"));
            using var waitForLink = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (FindUpdate() == null) await Task.Delay(25, waitForLink.Token);
            window.UpdateLayout();
            var link = FindUpdate()!;
            var hit = link.TranslatePoint(new Point(link.Bounds.Width - 8, link.Bounds.Height / 2), window)!.Value;
            window.MouseDown(hit, MouseButton.Left);
            window.MouseUp(hit, MouseButton.Left);
            await Ready();
            await Frame(window, "mod-update-action");
            View<Border>("ConfirmPanel").IsVisible.Should().BeTrue();
            View<TextBlock>("ConfirmTitle").Text.Should().Contain("NeonXL");
            Click("ConfirmCancel");
            await Frame(window, "versions");
            var versionPage = View<Grid>("VersionsView");
            versionPage.IsVisible.Should().BeTrue();
            versionPage.RowDefinitions.Should().HaveCount(3);
            var tableBottom = versions.TranslatePoint(new Point(0, versions.Bounds.Height), versionPage)!.Value.Y;
            (versionPage.Bounds.Height - tableBottom).Should().BeLessThan(8);
            var ready = Rows().Single(v => v.Name == "NeonXL" && v.Installed);
            ready.HasUpdate.Should().BeTrue();
            ready.Version.Should().Be("1.11.3");
            ready.Target.Should().Be("1.11.4");
            ready.Preview.Should().NotBeNull();
            ready.Preview!.PixelSize.Width.Should().BeGreaterThan(100);
            await VerifyViewer(window, workshop, ready);
            // The chevron is also available on unselected rows. Its action must follow the clicked mod.
            var city = Rows().Single(v => v.Name == "Городские огни");
            versions.SelectedItem.Should().NotBeSameAs(city);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();
            var arrow = versions.GetVisualDescendants().OfType<Button>().Single(b =>
                b.Name == "RowDetailsButton" && b.IsEffectivelyVisible && b.DataContext == city);
            var center = arrow.TranslatePoint(new Point(arrow.Bounds.Width / 2, arrow.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            View<Border>("DetailHeader").DataContext.Should().BeSameAs(city);
            Click("BackToVersionsButton");
            versions.SelectedItem.Should().BeSameAs(city);
            RowAction(versions, "RowPreviewButton");
            await Frame(window, "preview-empty");
            View<StackPanel>("PreviewEmpty").IsEffectivelyVisible.Should().BeTrue();
            View<TextBlock>("PreviewEmptyTitle").Text.Should().Be(UiText.ArtEmpty);
            View<Grid>("PreviewActions").IsVisible.Should().BeFalse();
            Click("BindPreviewButton");
            await Frame(window, "preview-link");
            View<Border>("PageCard").IsEffectivelyVisible.Should().BeTrue();
            View<TextBox>("PageInput").IsFocused.Should().BeTrue();
            Click("BackToVersionsButton");
            versions.SelectedItem = Rows().Single(v => v.Name == "NeonXL" && v.Installed);
            Rows().Where(v => v.CanRemove).Should().HaveCountGreaterThanOrEqualTo(2);
            View<Button>("CleanVersionsButton").IsVisible.Should().BeTrue();

            Click("VUpdates");
            await Frame(window, "versions-updates");
            Rows().Should().ContainSingle(v => v.Name == "NeonXL");
            Action("UpdateVersionButton");
            View<Border>("ConfirmPanel").IsVisible.Should().BeTrue();
            var remove = View<CheckBox>("RemovePreviousVersion");
            remove.IsVisible.Should().BeTrue();
            remove.IsChecked.Should().BeTrue();
            await Frame(window, "versions-confirm");
            remove.IsChecked = false;
            Click("ConfirmCancel");
            LibraryItem.Load(conn.Db, added[0].Id).IsValid().Should().BeTrue();
            Click("VAll");
            window.Width = 940;
            window.Height = 620;
            await Frame(window, "versions-compact");
            Action("UpdateVersionButton");
            remove.IsChecked.Should().BeTrue();
            Click("ConfirmButton");
            await WaitForCompletion(string.Format(UiText.VUpdateCleaned, "1.11.4"));
            Rows().Single(v => v.Name == "NeonXL").Installed.Should().BeTrue();
            LibraryItem.Load(conn.Db, added[0].Id).IsValid().Should().BeFalse();
            File.Exists(files[0]).Should().BeTrue();
            await Frame(window, "versions-after");

            window.Width = 1280;
            window.Height = 780;
            Click("VOlder");
            var search = View<TextBox>("VersionSearch");
            search.Text = "дождя";
            await Frame(window, "versions-older");
            Rows().Should().ContainSingle().Which.Version.Should().Be("2.0.0");
            Action("DeleteVersionButton");
            remove.IsVisible.Should().BeFalse();
            Click("ConfirmCancel");
            Click("CleanVersionsButton");
            View<TextBlock>("ConfirmInfo").Text.Should().Contain("После дождя v2.0.0.zip").And.NotContain("Северное сияние");
            await Frame(window, "versions-clean");
            Click("ConfirmButton");
            await WaitForCompletion(string.Format(UiText.VDeleteDone, 1));
            LibraryItem.Load(conn.Db, added[2].Id).IsValid().Should().BeFalse();
            LibraryItem.Load(conn.Db, added[4].Id).IsValid().Should().BeTrue();
            File.Exists(files[2]).Should().BeTrue();

            search.Text = "";
            Click("VAll");
            workshop.FindControl<Button>("CheckVersionsButton").Should().BeNull();
            Click("NavOpenMods");
            await Frame(window, "installed-versions");
            window.GetVisualDescendants().OfType<VersionLink>().Should().NotBeEmpty();
            ReturnToWorkbench();
            await Ready();
            workshop.IsVisible.Should().BeTrue();
            View<Grid>("VersionsView").IsVisible.Should().BeTrue();
            Click("NavArchiveCheck");
            Click("ClearButton");
            var extra = VersionCatalogTests.Archive(root, "Покрытие", "1.3.4", "surface");
            await workshop.AddArchivesAsync([extra]);
            Click("QueueToLibrary");
            await WaitForCompletion(string.Format(UiText.VAddedCount, 1));
            Rows().Single(v => v.Name == "Покрытие").Installed.Should().BeFalse();
            File.Exists(extra).Should().BeTrue();
            // The profile picker sets the game even when a mod only exists in another profile.
            var more = await catalog.AddArchivesAsync([
                VersionCatalogTests.Archive(root, "NeonXL", "1.12.0", "neon", pictures[0]),
                VersionCatalogTests.Archive(root, "Вечернее небо", "1.0.0", "sky", pictures[3]),
            ], default);
            await manager.InstallItem(LibraryItem.Load(conn.Db, added[1].Id), source.LoadoutId);
            window.ReviewLibraryUpdates(copy.Id, null, keepOld: true);
            await Ready();
            View<Border>("ConfirmPanel").IsVisible.Should().BeTrue();
            remove.IsChecked.Should().BeFalse();
            Click("ConfirmCancel");
            Click("VAll");
            await Frame(window, "versions-batch");
            Click("UpdateAllButton");
            remove.IsChecked.Should().BeTrue();
            View<TextBlock>("ConfirmInfo").Text.Should().Contain(copy.Name).And.Contain(source.Name)
                .And.Contain("NeonXL").And.Contain("Вечернее небо");
            await Frame(window, "versions-batch-confirm");
            Click("ConfirmButton");
            workshop.IsMutating.Should().BeTrue();
            workshop.DeferCloseIfBusy(() => throw new InvalidOperationException()).Should().BeTrue();
            View<TextBlock>("Notice").Text.Should().Be(UiText.WaitBeforeClose);
            await WaitForCompletion(string.Format(UiText.VQueueFinish, 2, 2, 2));
            await Frame(window, "versions-batch-complete");
            var after = (await catalog.ReadAsync(copy.Id, default)).Single(x => x.File.Id == more[0].Id);
            after.File.IsInstalled(source.LoadoutId).Should().BeTrue();
            after.File.IsInstalled(copy.Id).Should().BeTrue();
            LibraryItem.Load(conn.Db, added[1].Id).IsValid().Should().BeFalse();
            LibraryItem.Load(conn.Db, added[6].Id).IsValid().Should().BeFalse();
            View<Button>("UpdateAllButton").IsVisible.Should().BeFalse();

            var newest = await catalog.AddArchivesAsync([
                VersionCatalogTests.Archive(root, "NeonXL", "1.12.2", "neon", pictures[0]),
                VersionCatalogTests.Archive(root, "Вечернее небо", "1.1.0", "sky", pictures[3]),
            ], default);
            Click("NavVersions");
            await Ready();
            Click("VAll");
            versions.SelectedItem = Rows().Single(r => r.Name == "NeonXL" && r.Installed);
            RowAction(versions, "RowDetailsButton");
            View<ScrollViewer>("ModPanel").IsEffectivelyVisible.Should().BeTrue();
            Click("PinButton");
            await WaitForCompletion(string.Format(UiText.RPinnedInfo, "1.12.0"));
            Click("BackToVersionsButton");
            Click("VPinned");
            Rows().Should().ContainSingle(r => r.Pinned && !r.HasUpdate && !r.CanRemove);
            await Frame(window, "versions-pinned");
            RowAction(versions, "RowDetailsButton");
            Click("PinButton");
            await WaitForCompletion(UiText.RUnpinnedInfo);
            Click("BackToVersionsButton");
            Click("VAll");
            versions.SelectedItem = Rows().Single(r => r.Name == "Вечернее небо" && r.Installed);
            RowAction(versions, "RowDetailsButton");
            Click("DetailPreviewButton");
            await Frame(window, "preview-details");
            View<TextBlock>("PreviewName").Text.Should().Be("Вечернее небо");
            View<Button>("PreviewNext").IsEffectivelyVisible.Should().BeFalse();
            Click("ClosePreviewButton");
            View<ScrollViewer>("ModPanel").IsEffectivelyVisible.Should().BeTrue();
            var partner = View<ComboBox>("LinkPeer");
            partner.SelectedItem = partner.Items.Cast<object>().Single(o => o.ToString()!.Contains("NeonXL"));
            View<ComboBox>("LinkKind").SelectedIndex = (int)RelationKind.Dependency;
            View<TextBox>("LinkMinimum").Text = "1.12.0";
            View<ComboBox>("LinkMode").SelectedIndex = (int)FollowRule.Wait;
            await Frame(window, "mod-details");
            Click("SaveLinkButton");
            await WaitForCompletion(UiText.RUpdated);
            View<StackPanel>("LinkedList").Children.Should().ContainSingle();
            await Frame(window, "mod-linked");
            window.Width = 940;
            window.Height = 620;
            await Frame(window, "mod-compact");
            window.Width = 1280;
            window.Height = 800;
            Click("DetailUpdate");
            View<TextBlock>("ConfirmInfo").Text.Should().Contain("NeonXL").And.Contain("Вечернее небо").And.Contain(UiText.RJoined);
            var retain = View<CheckBox>("RetainPreviousVersion");
            retain.IsVisible.Should().BeTrue();
            retain.IsChecked = true;
            await Frame(window, "versions-linked-confirm");
            var confirmation = View<ScrollViewer>("ConfirmationScroll");
            confirmation.Extent.Height.Should().BeLessThanOrEqualTo(confirmation.Viewport.Height + 1);
            window.Width = 940;
            window.Height = 620;
            await Frame(window, "versions-confirm-compact");
            var button = View<Button>("ConfirmButton");
            var bottom = button.TranslatePoint(new Point(0, button.Bounds.Height), window)!.Value;
            bottom.Y.Should().BeInRange(1, window.Bounds.Height);
            window.Width = 1280;
            window.Height = 800;
            Click("ConfirmButton");
            await WaitForCompletion(string.Format(UiText.VQueueFinish, 2, 2, 2) + " " + UiText.RRetained);
            Rows().Should().Contain(r => r.Choice.File.Id == newest[0].Id && r.Installed);
            Rows().Should().NotContain(r => r.Choice.File.Id == more[0].Id);
            Click("HistoryButton");
            await Frame(window, "versions-history");
            var activity = View<ListBox>("ActivityList");
            var undo = activity.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == "ActivityAction" && b.IsEffectivelyVisible && b.Content as string == UiText.RUndo);
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Frame(window, "versions-undo");
            Click("ConfirmButton");
            await WaitForCompletion(UiText.RUndoDone);
            Rows().Should().Contain(r => r.Choice.File.Id == more[0].Id && r.Installed);
            Rows().Should().Contain(r => r.Choice.File.Id == more[1].Id && r.Installed);
            await Frame(window, "versions-restored");
            Click("ToolsQueueButton");
            View<TextBlock>("ActivityEmpty").Text.Should().Be(UiText.RQueueEmpty);
            Click("BackToVersionsButton");
            View<Grid>("VersionsView").IsEffectivelyVisible.Should().BeTrue();

            // Exercise the account, REST, archive binding, notes and persistent queue through the controls.
            Click("NavAccount");
            var mock = services.GetRequiredService<NexusAccountTests.FixtureHandler>();
            mock.Mode = "free";
            await AddUpdatePageAsync(conn, 98531);
            var initialChecks = mock.UpdateChecks;
            var response = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            mock.AllowUpdateResponse = response.Task;
            View<TextBox>("PersonalKey").Text = "preview-only";
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Click("ConnectKeyButton");
            await Ready();
            View<TextBlock>("AccountPlan").Text.Should().Be("Free");
            var status = View<TextBlock>("LastVersionCheck");
            // A background response must not close the gallery or change the selected archive.
            status.Text.Should().Be(UiText.VChecking);
            Click("NavVersions");
            await Ready();
            var visible = Rows().Single(r => r.Choice.File.Id == added[3].Id);
            versions.SelectedItem = visible;
            RowAction(versions, "RowPreviewButton");
            View<Grid>("PreviewPanel").IsVisible.Should().BeTrue();
            response.SetResult();
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                while (status.Text == UiText.AccountCheckNo || status.Text == UiText.VChecking)
                    await Task.Delay(25, timeout.Token);
            status.Text.Should().NotBeNullOrEmpty().And.NotBe(UiText.AccountCheckError);
            View<Grid>("PreviewPanel").IsVisible.Should().BeTrue();
            versions.SelectedItem.Should().BeSameAs(visible);
            Click("ClosePreviewButton");
            Click("NavAccount");
            status.IsEffectivelyVisible.Should().BeTrue();
            mock.UpdateChecks.Should().Be(initialChecks + 1);
            View<ComboBox>("CheckInterval").SelectedIndex = 1;
            await Frame(window, "automatic-check");
            mock.UpdateChecks.Should().Be(initialChecks + 1);
            View<ComboBox>("CheckInterval").SelectedIndex = 2;
            Click("NavVersions");
            await Ready();
            versions.SelectedItem = Rows().Single(r => r.Choice.File.Id == added[3].Id);
            RowAction(versions, "RowDetailsButton");
            var input = View<TextBox>("PageInput");
            input.Text = "https://www.nexusmods.com/skyrimspecialedition/mods/95422";
            await Ready();
            Click("FindPageButton");
            await WaitForCompletion(UiText.RInvalidPage);
            input.Text = "95422";
            await Ready();
            Click("FindPageButton");
            await Ready();
            var remote = View<ComboBox>("PageFiles");
            remote.ItemCount.Should().Be(2, View<TextBlock>("Notice").Text);
            remote.SelectedIndex.Should().Be(-1);
            remote.SelectedItem = remote.Items.OfType<PageFile>().Single(f => f.Number == 954220);
            await Frame(window, "mod-bind");
            Click("LinkPageButton");
            View<TextBlock>("ConfirmInfo").Text.Should().Contain(UiText.RSizeWarning);
            Click("ConfirmButton");
            await WaitForCompletion(UiText.RLinkDone);
            View<Button>("OpenModPageButton").IsEffectivelyVisible.Should().BeTrue();
            Click("DetailPreviewButton");
            using (var loaded = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                while (View<Border>("PreviewLoading").IsVisible) await Task.Delay(25, loaded.Token);
            View<TextBlock>("PreviewSource").Text.Should().Contain("Nexus Mods");
            View<TextBlock>("PreviewCount").Text.Should().Be("1  /  2");
            await Frame(window, "preview-nexus");
            mock.Images.Should().Be(1);
            Click("ClosePreviewButton");
            Click("GetNotes");
            await Ready();
            View<SelectableTextBlock>("NotesText").Text.Should().StartWith("2.3.0").And.Contain("отражения");
            Click("MoreNotes");
            View<SelectableTextBlock>("NotesText").Text.Should().Contain("2.0.0");
            await Frame(window, "mod-notes");
            var chosen = Rows().Single(r => r.Choice.File.Id == added[3].Id);
            chosen.Target.Should().Be("2.3.0");
            await FluentActions.Awaiting(() => catalog.UpdateBatchAsync([chosen.Choice], true, false, default,
                    (_, _, _, _) => throw new OperationCanceledException(),
                    options: new BatchOptions(copy.Id, true, true, catalog.Relations())))
                .Should().ThrowAsync<OperationCanceledException>();
            Click("ToolsQueueButton");
            await Frame(window, "versions-queue");
            void ActivityButton(string name) => activity.GetVisualDescendants().OfType<Button>()
                .Single(b => b.Name == name && b.IsEffectivelyVisible)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ActivityButton("ActivityAction");
            await Ready();
            View<Border>("ConfirmPanel").IsVisible.Should().BeTrue(View<TextBlock>("Notice").Text);
            View<TextBlock>("ConfirmInfo").Text.Should().Contain("2.3.0").And.Contain(UiText.VQueueFree);
            View<CheckBox>("RetainPreviousVersion").IsChecked.Should().BeTrue();
            Click("ConfirmCancel");
            await Frame(window, "versions-queue-resume");
            ActivityButton("ActivityDiscard");
            Click("ConfirmButton");
            await WaitForCompletion(UiText.RDiscarded);
            catalog.Pending().Should().BeEmpty();
            Click("BackToVersionsButton");
            versions.SelectedItem = Rows().Single(r => r.Choice.File.Id == added[3].Id);
            RowAction(versions, "RowDetailsButton");
            Click("UnlinkPageButton");
            await WaitForCompletion(UiText.RUnbound);
            Click("NavAccount");
            Click("LogoutButton");
            await Ready();
            installation.LocatorResult.Path.Combine(mod).FileExists.Should().BeFalse();
        });
    }

    private async Task AddUpdatePageAsync(IConnection conn, uint page)
    {
        // Each window gets its own check outside the shared client’s cooldown.
        services.GetRequiredService<FakeTimeProvider>().Advance(TimeSpan.FromMinutes(1));
        using var tx = conn.BeginTransaction();
        _ = new NexusModsModPageMetadata.New(tx)
        {
            Name = "Night City",
            Uid = new ModUid(ModId.From(page), NexusModsGameId.From(3333)),
            GameDomain = GameDomain.From("cyberpunk2077"),
            UpdatedAt = DateTimeOffset.UtcNow,
            DataUpdatedAt = DateTimeOffset.UtcNow,
        };
        await tx.Commit();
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

    private static void RowAction(ListBox list, string name)
    {
        list.SelectedItem.Should().NotBeNull();
        list.ScrollIntoView(list.SelectedItem!);
        list.UpdateLayout();
        var button = list.GetVisualDescendants().OfType<Button>().Single(b =>
            b.Name == name && b.DataContext == list.SelectedItem && b.IsEffectivelyVisible && b.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task VerifyViewer(MainWindow window, WorkbenchView workshop, VersionRow row)
    {
        T Get<T>(string name) where T : Control => workshop.FindControl<T>(name)!;
        void Click(string name)
        {
            var action = Get<Button>(name);
            action.IsEffectivelyVisible.Should().BeTrue(name);
            action.IsEffectivelyEnabled.Should().BeTrue(name);
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPressQwerty(key, modifiers);
            window.KeyReleaseQwerty(key, modifiers);
        }
        async Task Loaded()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (Get<Border>("PreviewLoading").IsVisible || Get<Grid>("BusyPanel").IsVisible)
                await Task.Delay(15, timeout.Token);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
        var list = Get<ListBox>("VersionList");
        var viewer = Get<Grid>("PreviewPanel");
        var image = Get<Image>("PreviewFull");
        var tile = list.GetVisualDescendants().OfType<Button>().Single(button =>
            button.Name == "RowPreviewButton" && button.IsEffectivelyVisible && button.DataContext == row);
        window.UpdateLayout();
        var point = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        await Loaded();
        viewer.IsVisible.Should().BeTrue();
        list.SelectedItem.Should().BeSameAs(row);
        Get<TextBlock>("PreviewName").Text.Should().Be("NeonXL");
        Get<TextBlock>("PreviewSource").Text.Should().Contain(UiText.ArtArchive);
        Get<TextBlock>("PreviewCount").Text.Should().Be("1  /  2");
        image.Source!.Size.Width.Should().Be(1152);
        await Frame(window, "preview");
        Press(PhysicalKey.ArrowRight);
        await Loaded();
        Get<TextBlock>("PreviewCount").Text.Should().Be("2  /  2");
        window.Width = 940;
        window.Height = 620;
        await Frame(window, "preview-compact");
        Click("PreviewPrev");
        await Loaded();
        Get<TextBlock>("PreviewCount").Text.Should().Be("1  /  2");
        Press(PhysicalKey.Escape);
        viewer.IsVisible.Should().BeFalse();
        image.Source.Should().BeNull();

        // Click the row text, not its thumbnail. Space-up must not trigger the close button.
        var item = list.GetVisualDescendants().OfType<ListBoxItem>().Single(x => x.DataContext == row);
        var text = item.TranslatePoint(new Point(125, item.Bounds.Height / 2), window)!.Value;
        window.MouseDown(text, MouseButton.Left);
        window.MouseUp(text, MouseButton.Left);
        item.IsFocused.Should().BeTrue();
        Press(PhysicalKey.Enter);
        Get<ScrollViewer>("ModPanel").IsEffectivelyVisible.Should().BeTrue();
        Get<Border>("DetailHeader").DataContext.Should().BeSameAs(row);
        Get<Button>("ChooseFileButton").IsEffectivelyVisible.Should().Be(row.CanChooseFile);
        await Frame(window, "mod-actions-compact");
        Press(PhysicalKey.Escape);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        list.IsKeyboardFocusWithin.Should().BeTrue();
        Press(PhysicalKey.Space);
        await Loaded();
        viewer.IsVisible.Should().BeTrue();
        image.Source.Should().NotBeNull();
        for (var i = 0; i < 12; i++)
        {
            Press(PhysicalKey.Tab, i < 6 ? RawInputModifiers.None : RawInputModifiers.Shift);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var focus = window.FocusManager?.GetFocusedElement() as Control;
            focus.Should().NotBeNull();
            focus!.GetVisualAncestors().Should().Contain(viewer);
        }
        Press(PhysicalKey.Escape);
        item.IsFocused.Should().BeTrue();
        Press(PhysicalKey.Space);
        await Loaded();
        Click("PreviewNext");
        await Loaded();
        Click("SetCoverButton");
        await Loaded();
        Get<TextBlock>("Notice").Text.Should().Be(UiText.VCoverOk);
        viewer.IsVisible.Should().BeFalse();
        RowAction(list, "RowPreviewButton");
        await Loaded();
        Get<TextBlock>("PreviewSource").Text.Should().Contain(UiText.ArtCustom);
        Get<TextBlock>("PreviewCount").Text.Should().Be("1  /  2");
        await Frame(window, "preview-custom");
        Click("ResetCoverButton");
        Get<Border>("ConfirmPanel").IsVisible.Should().BeTrue();
        Click("ConfirmButton");
        await Loaded();
        Get<TextBlock>("Notice").Text.Should().Be(UiText.ArtResetOk);
        RowAction(list, "RowPreviewButton");
        await Loaded();
        var outside = new Point(17, 140);
        window.MouseDown(outside, MouseButton.Left);
        window.MouseUp(outside, MouseButton.Left);
        viewer.IsVisible.Should().BeFalse();
        Get<Grid>("VersionsView").IsVisible.Should().BeTrue();
        RowAction(list, "RowPreviewButton");
        Click("ClosePreviewButton");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        viewer.IsVisible.Should().BeFalse();
        image.Source.Should().BeNull();
        window.Width = 1280;
        window.Height = 800;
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
