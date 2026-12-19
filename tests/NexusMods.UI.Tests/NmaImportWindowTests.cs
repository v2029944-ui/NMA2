using Avalonia;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Controls.Settings.SettingEntries;
using NexusMods.App.UI.Helpers;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Tests.Framework;
using QoiSharp;
using QoiSharp.Codec;
using SkiaSharp;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class NmaImportWindowTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public void SavedToolTabsRestoreWithAndWithoutAProfile()
    {
        var options = services.GetRequiredService<JsonSerializerOptions>();
        var profile = LoadoutId.From(EntityId.From(12345));
        foreach (var tool in Enum.GetValues<ModTool>())
        {
            foreach (var id in new LoadoutId?[] { null, profile })
            {
                var tab = new ModToolContext { Tool = tool, Profile = id }.Page();
                var json = JsonSerializer.Serialize(tab, options);
                json.Should().Contain("NexusMods.App.UI.Pages.ModToolContext");
                JsonSerializer.Deserialize<PageData>(json, options).Should().Be(tab);
            }
        }
    }

    private static NmaMod Thumbnail(byte[] data) => new(EntityId.From(1), "Мод", "mod.zip", "1.0",
        "Cyberpunk 2077", 100, 1, NmaStatus.Ready, [])
    {
        ReadThumbnail = _ => Task.FromResult(data),
    };

    private static byte[] QoiCover()
    {
        var pixels = new byte[90 * 50 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 220;
            pixels[i + 1] = 80;
            pixels[i + 2] = 40;
            pixels[i + 3] = 255;
        }
        return QoiEncoder.Encode(new QoiImage(pixels, 90, 50, Channels.RgbWithAlpha, ColorSpace.SRgb));
    }

    [Fact]
    public async Task GeneratedTilesAreSharedWithoutHidingARealCover()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        var root = Directory.CreateTempSubdirectory("nma2-tiles-");
        try
        {
            var art = new ModArtwork(services, root.FullName);
            var info = ModDetails.FromName("Ночной город v1.0.zip");
            var tiles = await Task.WhenAll(Enumerable.Range(0, 8)
                .Select(_ => Task.Run(() => art.LoadAsync(info, null, default))));
            tiles.Should().OnlyContain(tile => ReferenceEquals(tile, tiles[0]));
            tiles[0].PixelSize.Should().Be(new PixelSize(160, 90));
            using var cover = new MemoryStream(VersionArt.FullCover(1));
            await art.SaveAsync(info, cover, default);
            var real = await art.LoadAsync(info, null, default);
            real.Should().NotBeSameAs(tiles[0]);
            real.PixelSize.Should().Be(new PixelSize(256, 144));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task OriginalQoiThumbnailKeepsItsSizeAndColorsAndDoesNotReadTheArchive()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        var reads = 0;
        var mod = Thumbnail(QoiCover()) with
        {
            ReadArchiveCover = _ => { reads++; return Task.FromResult(Array.Empty<byte>()); },
        };
        using var image = await NmaImportArtwork.LoadAsync(mod, default);
        image.Should().NotBeNull();
        reads.Should().Be(0);
        image!.PixelSize.Should().Be(new PixelSize(90, 50));
        await WindowHost.OnUi(() =>
        {
            var wizard = new NmaImportView();
            var panel = wizard.FindControl<Border>("CoverPanel")!;
            var cover = wizard.FindControl<Image>("Cover")!;
            cover.Source = image;
            panel.IsVisible = true;
            panel.Measure(new Size(214, 300));
            panel.Arrange(new Rect(0, 0, 214, panel.DesiredSize.Height));
            cover.Bounds.Size.Should().Be(new Size(90, 50));
            cover.Source = null;
            return Task.CompletedTask;
        });
        using var stream = new MemoryStream();
        image.Save(stream);
        using var pixels = SKBitmap.Decode(stream.ToArray());
        pixels.GetPixel(32, 19).Should().Be(new SKColor(220, 80, 40, 255));
    }

    [Fact]
    public async Task InvalidThumbnailFallsBackToEmbeddedImageAndCancellationStopsBothReads()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        var bytes = QoiCover();
        var oversized = bytes.ToArray();
        oversized[4] = 0x7f;
        foreach (var bad in new[] { Array.Empty<byte>(), bytes[..13], bytes[..^2], oversized })
        {
            var item = Thumbnail(bad);
            (await NmaImportArtwork.LoadAsync(item, default)).Should().BeNull();
            var fallback = item with { ReadArchiveCover = _ => Task.FromResult(VersionArt.FullCover(1)) };
            using var picture = await NmaImportArtwork.LoadAsync(fallback, default);
            picture!.PixelSize.Should().Be(new PixelSize(256, 144));
        }
        var reads = 0;
        var cancelled = Thumbnail(bytes) with
        {
            ReadArchiveCover = _ => { reads++; return Task.FromResult(bytes); },
        };
        using var source = new CancellationTokenSource();
        source.Cancel();
        await FluentActions.Awaiting(() => NmaImportArtwork.LoadAsync(cancelled, source.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        reads.Should().Be(0);
    }

    private sealed class LargeLibrary : INmaImportService
    {
        public string DefaultFolder => @"D:\Synthetic";
        public int Previews;
        public int Writes;

        public Task<NmaPreview> PreviewAsync(NmaSource source, IProgress<NmaProgress>? progress, CancellationToken token)
        {
            if (++Previews > 1) return WaitForCancellation(token);
            return Task.Run(() =>
            {
                var rows = Enumerable.Range(1, 10000).Select(i => new NmaMod(EntityId.From((ulong)i), $"Мод {i:D5}",
                    $"sample{i}.zip", "2.0", "Cyberpunk 2077", 1024, 1, NmaStatus.Ready, [])).ToArray();
                return new NmaPreview(source, "test", rows, [], 10, 0);
            }, token);
        }

        private static async Task<NmaPreview> WaitForCancellation(CancellationToken token)
        {
            await Task.Delay(TimeSpan.FromSeconds(15), token);
            throw new TimeoutException();
        }

        public Task<NmaResult> ConnectAsync(NmaPreview preview, NmaSelection selection, IProgress<NmaProgress>? progress,
            CancellationToken token)
        {
            Writes++;
            throw new InvalidOperationException();
        }
    }

    [Fact]
    public async Task SharedGameIconsRespectRequestedSizeAndSettingsKeepFormattedText()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        var game = NmaFixture.Game(services).Game;
        var icons = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => ImageHelper.LoadGameIconAsync(game, 29, NullLogger.Instance).AsTask()));
        icons[0].Should().NotBeNull();
        icons.Should().OnlyContain(icon => ReferenceEquals(icon, icons[0]));
        icons[0]!.PixelSize.Width.Should().Be(29);
        var other = await ImageHelper.LoadGameIconAsync(game, 44, NullLogger.Instance);
        other.Should().NotBeSameAs(icons[0]);
        other!.PixelSize.Width.Should().Be(44);
        SettingEntryView.NeedsMarkdown("Автоматически проверять обновления").Should().BeFalse();
        SettingEntryView.NeedsMarkdown("**Внимание**").Should().BeTrue();
        SettingEntryView.NeedsMarkdown("[Nexus Mods](https://www.nexusmods.com)").Should().BeTrue();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SearchAndSelectionStayInSyncAcrossReview(bool selectImmediately)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var service = new LargeLibrary();
            var wizard = new NmaImportView(service, host.Window.ModTools);
            var panel = new Window { Width = 900, Height = 620, Content = wizard };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            void Click(string name) => wizard.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try
            {
                panel.Show(host.Window);
                Click("Next");
                while (wizard.Busy) await Task.Delay(20, timeout.Token);
                var list = wizard.FindControl<ListBox>("Rows")!;
                var search = wizard.FindControl<TextBox>("SearchBox")!;
                list.Items.OfType<NmaImportRow>().First().Selected = true;
                search.Text = "Мод 09992";
                if (selectImmediately) Click("SelectVisible");
                Click("Next");
                var review = wizard.FindControl<ListBox>("ReviewRows")!;
                review.ItemCount.Should().Be(selectImmediately ? 2 : 1);
                await Task.Delay(260, timeout.Token);
                Click("Back");
                list.Items.OfType<NmaImportRow>().Should().ContainSingle().Which.Name.Should().Be("Мод 09992");
                Click("SelectVisible");
                Click("Next");
                review.ItemCount.Should().Be(selectImmediately ? 1 : 2);
                service.Writes.Should().Be(0);
            }
            finally { panel.Close(); }
        });
    }

    [Fact]
    public async Task TenThousandRowsAreVirtualizedAndClosingCancelsAnUnfinishedPreview()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var service = new LargeLibrary();
            var session = host.Window.ModTools;
            var wizard = new NmaImportView(service, session);
            var panel = new Window { Width = 900, Height = 620, Content = wizard };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            void Click(string name) => wizard.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try
            {
                panel.Show(host.Window);
                panel.UpdateLayout();
                service.Previews.Should().Be(0);
                var watch = Stopwatch.StartNew();
                Click("Next");
                while (wizard.Busy) await Task.Delay(20, timeout.Token);
                panel.UpdateLayout();
                var list = wizard.FindControl<ListBox>("Rows")!;
                list.ItemCount.Should().Be(10000);
                var visible = list.GetVisualDescendants().OfType<ListBoxItem>().Count();
                visible.Should().BeInRange(1, 50);
                var elapsed = watch.ElapsedMilliseconds;
                wizard.FindControl<TextBox>("SearchBox")!.Text = "Мод 09992";
                while (list.ItemCount != 1) await Task.Delay(20, timeout.Token);
                Click("SelectVisible");
                list.Items.OfType<NmaImportRow>().Single().Name.Should().Be("Мод 09992");
                Click("Next");
                wizard.FindControl<ListBox>("ReviewRows")!.ItemCount.Should().Be(1);
                Click("Back");
                Click("Back");
                Click("Next");
                wizard.Busy.Should().BeTrue();
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                session.DeferCloseIfBusy(() => ready.TrySetResult()).Should().BeTrue();
                await ready.Task.WaitAsync(timeout.Token);
                wizard.Busy.Should().BeFalse();
                service.Writes.Should().Be(0);
                if (Environment.GetEnvironmentVariable("NMA2_SCREENSHOTS") is { Length: > 0 } output)
                {
                    Directory.CreateDirectory(output);
                    await File.WriteAllTextAsync(Path.Combine(output, "import-metrics.txt"),
                        $"rows=10000 realized={visible} preview_ms={elapsed}");
                }
            }
            finally { panel.Close(); }
        });
    }

    [Fact]
    public async Task NativeWizardNeedsSeparateReviewAndConsentAndDoesNotApplyTheNewProfile()
    {
        using var lab = new NmaFixture();
        await lab.Populate();
        var original = NmaFixture.Digest(lab.Folder);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var conn = services.GetRequiredService<IConnection>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Ночной город");
        // A previous test may already have a synced profile for this installation.
        var syncedBefore = Loadout.Load(conn.Db, profile.Id).Installation.LastSyncedLoadoutId.Value;
        var before = LocalFile.All(conn.Db).Count();
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            window.Width = 1280;
            window.Height = 800;
            window.OpenMyGames();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();

            void Click(Control control)
            {
                window.UpdateLayout();
                control.IsEffectivelyVisible.Should().BeTrue(control.Name);
                control.IsEffectivelyEnabled.Should().BeTrue(control.Name);
                var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                window.MouseMove(center);
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
                window.MouseMove(new Point(590, 23));
                window.UpdateLayout();
            }

            async Task Frame(string id)
            {
                await Task.Delay(130);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                window.UpdateLayout();
                var path = Environment.GetEnvironmentVariable("NMA2_SCREENSHOTS");
                if (string.IsNullOrEmpty(path)) return;
                Directory.CreateDirectory(path);
                using var frame = window.CaptureRenderedFrame();
                frame!.Save(Path.Combine(path, "import-" + id + ".png"));
            }

            var menu = window.GetVisualDescendants().OfType<LeftMenuItemView>().Single(b => b.IsEffectivelyVisible && b.Name == "ImportItem");
            Click(menu);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();
            var wizard = window.GetVisualDescendants().OfType<NmaImportView>().Single();
            T Get<T>(string name) where T : Control => wizard.FindControl<T>(name)!;
            var next = Get<Button>("Next");
            var list = Get<ListBox>("Rows");
            var source = Get<TextBox>("SourceFolder");

            async Task WaitFor(NmaImportView.Step expected)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (wizard.Busy) await Task.Delay(25, timeout.Token);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                window.UpdateLayout();
                wizard.Current.Should().Be(expected, Get<TextBlock>("Message").Text ?? "expected step");
            }

            wizard.Current.Should().Be(NmaImportView.Step.Source);
            source.Text = @"D:\NexusMods.App";
            await Frame("source");
            source.Text = lab.Source.Folder;
            Click(next);
            await WaitFor(NmaImportView.Step.Pick);
            list.ItemCount.Should().Be(4);
            next.IsEnabled.Should().BeFalse();
            var search = Get<TextBox>("SearchBox");
            search.Text = "1.11.4";
            await Task.Delay(240);
            list.ItemCount.Should().Be(1);
            Click(Get<Button>("SelectVisible"));
            search.Text = "";
            await Task.Delay(240);
            Click(Get<Button>("ProfilesButton"));
            list.ItemCount.Should().Be(2);
            var first = list.GetVisualDescendants().OfType<CheckBox>().First();
            Click(first);
            first.IsChecked.Should().BeTrue();
            Get<TextBlock>("DetailFiles").Text.Should().Contain("1.11.3").And.Contain("2.1.0").And.Contain(UiText.NmaImportOff);
            await Frame("profiles");
            Get<Border>("Details").Bounds.Width.Should().Be(244);
            Click(Get<Button>("ModsButton"));
            list.Items.OfType<NmaImportRow>().Count(r => r.Selected).Should().Be(3);
            list.Items.OfType<NmaImportRow>().Count(r => r.Selected && !r.CanSelect).Should().Be(2);
            await Frame("mods");
            Get<TextBlock>("DetailNote").Text.Should().Contain("Ночной город");
            await Task.Delay(250);
            Get<Image>("Cover").Source.Should().NotBeNull();
            window.Width = 1000;
            window.Height = 660;
            await Frame("narrow");
            Get<Border>("Details").Bounds.Width.Should().Be(182);
            next.TranslatePoint(new Point(next.Bounds.Width, next.Bounds.Height), window)!.Value.Y.Should().BeLessThan(window.Bounds.Height);
            window.Width = 1280;
            window.Height = 800;
            await Frame("wide");
            Get<Border>("Details").Bounds.Width.Should().Be(208);
            Get<Border>("Details").Bounds.Height.Should().BeLessThan(list.Bounds.Height);
            Click(next);
            await WaitFor(NmaImportView.Step.Confirm);
            next.IsEnabled.Should().BeFalse();
            Get<ListBox>("ReviewRows").ItemCount.Should().Be(4);
            var consent = Get<CheckBox>("Acknowledge");
            Click(consent);
            next.IsEnabled.Should().BeTrue();
            Click(Get<Button>("Back"));
            await WaitFor(NmaImportView.Step.Pick);
            Click(next);
            await WaitFor(NmaImportView.Step.Confirm);
            consent.IsChecked.Should().BeFalse();
            next.IsEnabled.Should().BeFalse();
            await Frame("review");
            LocalFile.All(conn.Db).Count().Should().Be(before);
            Click(consent);
            Click(next);
            await WaitFor(NmaImportView.Step.Complete);
            await Frame("complete");
            LocalFile.All(conn.Db).Count().Should().Be(before + 3);
            Loadout.Load(conn.Db, profile.Id).Installation.LastSyncedLoadoutId.Value.Should().Be(syncedBefore);
            Click(next);
            wizard.Current.Should().Be(NmaImportView.Step.Source);
            list.ItemCount.Should().Be(0);
        }).WaitAsync(TimeSpan.FromSeconds(45));
        NmaFixture.Digest(lab.Folder).Should().Equal(original);
    }
}
