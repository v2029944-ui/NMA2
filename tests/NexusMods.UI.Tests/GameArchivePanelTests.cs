using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;
using NSubstitute;
using SkiaSharp;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GameArchivePanelTests(AvaloniaApp app)
{
    private sealed record Read(string Name, CancellationToken Token)
    {
        internal TaskCompletionSource<ArchiveInspection> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // The source deliberately answers after cancellation, including with faults.
    private sealed class Source : GameArchiveSource
    {
        internal readonly ConcurrentQueue<Read> Reads = new();

        protected override Task<ArchiveInspection> InspectAsync(string path, CancellationToken cancellationToken)
        {
            var call = new Read(path, cancellationToken);
            Reads.Enqueue(call);
            return call.Completion.Task;
        }

        internal async Task<Read> NextAsync(string expected)
        {
            await UntilAsync(() => !Reads.IsEmpty);
            Assert.True(Reads.TryDequeue(out var call));
            Assert.Equal(expected, call.Name);
            return call;
        }
    }

    private sealed class Session() : GamePreviewSession(new GamePreview(
        GameId.From("Fixture.Archive"), "Проверка", Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>()))
    {
        internal Source Reader { get; } = new();
        public override GameArchiveSource Archives => Reader;

        protected override Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
            CancellationToken cancellationToken) => Task.FromResult(new Observation(new GameInspection(
            DateTimeOffset.UnixEpoch, [], root, "fixture", "1", [], [], [])));
    }

    [Fact]
    public Task ArchivePromptDoesNotClaimAChangeForTheSameRoot() => WithPanel(async (window, panel, session) =>
    {
        await session.CheckAsync("Alpha", force: true);
        panel.Bind(session, session.State);
        var generation = session.State.Generation;
        Assert.Equal("Alpha", session.State.Result?.Selected);
        panel.Open("sample.zip");
        var first = await session.Reader.NextAsync("sample.zip");
        first.Completion.SetResult(Result("Original"));
        await UntilAsync(() => Title(panel) == "Original");
        var report = Get<StackPanel>(panel, "Report");
        var recheck = Get<Button>(panel, "Recheck");
        Frame(window);
        Assert.True(report.IsEffectivelyVisible);

        await session.CheckAsync();
        panel.Bind(session, session.State);
        Assert.Equal(generation, session.State.Generation);
        Assert.Equal("Original", Title(panel));
        Assert.True(report.IsEffectivelyVisible);
        Assert.Empty(session.Reader.Reads);

        await session.CheckAsync("Alpha", force: true);
        Assert.Equal(generation + 1, session.State.Generation);
        Assert.Equal("Alpha", session.State.Result?.Selected);
        BindWithLanguage(panel, session, "ru-RU");
        Frame(window);
        Assert.False(report.IsVisible);
        Assert.True(string.IsNullOrEmpty(Title(panel)));
        Assert.True(recheck.IsEffectivelyVisible);
        Assert.True(recheck.IsEffectivelyEnabled);
        Assert.Empty(session.Reader.Reads);
        Assert.Equal("Проверьте архив.", Summary(panel));

        Click(panel, "Recheck");
        var second = await session.Reader.NextAsync("sample.zip");
        Assert.NotSame(first, second);
        second.Completion.SetResult(Result("Fresh"));
        await UntilAsync(() => Title(panel) == "Fresh");
        Assert.True(report.IsEffectivelyVisible);
        Assert.Empty(session.Reader.Reads);
    });

    [Fact]
    public Task ArchivePromptDoesNotAssumeAnEarlierReadWhileChoosingAFile() => WithPanel(async (window, panel, session) =>
    {
        await session.CheckAsync("Alpha", force: true);
        panel.Bind(session, session.State);
        var generation = session.State.Generation;
        var open = Get<Button>(panel, "OpenArchive");
        var recheck = Get<Button>(panel, "Recheck");
        var picker = Substitute.For<IStorageProvider>();
        var files = new TaskCompletionSource<IReadOnlyList<IStorageFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        picker.OpenFilePickerAsync(Arg.Any<FilePickerOpenOptions>()).Returns(_ =>
        {
            calls++;
            return files.Task;
        });
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var storage = typeof(TopLevel).GetField("_storageProvider", flags)
            ?? throw new MissingFieldException(nameof(TopLevel), "_storageProvider");
        var pick = typeof(GameArchivePanel).GetMethod("PickAsync", flags)
            ?? throw new MissingMethodException(nameof(GameArchivePanel), "PickAsync");
        var saved = storage.GetValue(window);
        try
        {
            storage.SetValue(window, picker);
            Assert.Same(picker, window.StorageProvider);
            Assert.True(open.IsEffectivelyEnabled);
            Assert.False(recheck.IsVisible);
            // Keep the real handler task so its exit is observed even after the selection is invalidated.
            var pending = Assert.IsAssignableFrom<Task>(pick.Invoke(panel, null));
            Assert.Equal(1, calls);
            Assert.False(pending.IsCompleted);
            Assert.False(open.IsEffectivelyEnabled);

            await session.CheckAsync("Alpha", force: true);
            Assert.Equal(generation + 1, session.State.Generation);
            Assert.Equal("Alpha", session.State.Result?.Selected);
            BindWithLanguage(panel, session, "en-US");
            Frame(window);
            var message = Summary(panel);
            Assert.True(open.IsEffectivelyEnabled);
            Assert.False(recheck.IsVisible);
            Assert.False(Get<StackPanel>(panel, "Report").IsVisible);
            Assert.Empty(session.Reader.Reads);

            files.SetResult([]);
            await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, calls);
            Assert.False(recheck.IsVisible);
            Assert.Empty(session.Reader.Reads);
            Assert.Equal(message, Summary(panel));
            Assert.Equal("Check the archive.", message);
        }
        finally
        {
            files.TrySetResult([]);
            storage.SetValue(window, saved);
        }
    });

    private static void BindWithLanguage(GameArchivePanel panel, Session session, string name)
    {
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
            panel.Bind(session, session.State);
        }
        finally
        {
            CultureInfo.CurrentUICulture = saved;
        }
    }

    [Fact]
    public Task ChangingFilesThenReturningDoesNotReviveEarlierFactsOrFaults() => WithPanel(async (window, panel, session) =>
    {
        panel.Open("a.zip");
        var a = await session.Reader.NextAsync("a.zip");
        panel.Open("b.7z");
        var b = await session.Reader.NextAsync("b.7z");
        panel.Open("a.zip");
        var latest = await session.Reader.NextAsync("a.zip");
        await UntilAsync(() => a.Token.IsCancellationRequested && b.Token.IsCancellationRequested);
        Assert.False(latest.Token.IsCancellationRequested);
        Assert.False(Get<StackPanel>(panel, "Report").IsEffectivelyVisible);
        latest.Completion.SetResult(Result("Current"));
        await UntilAsync(() => Title(panel) == "Current");
        a.Completion.SetResult(Result("Old"));
        b.Completion.SetException(new IOException("stale"));
        await WindowHost.Flush();
        Frame(window);
        Assert.Equal("Current", Title(panel));
        Assert.Equal("Read Current", Summary(panel));
        Assert.False(Get<TextBlock>(panel, "Reading").IsVisible);
        Assert.False(Get<Button>(panel, "StopRead").IsVisible);
        Assert.Single(Get<ListBox>(panel, "Entries").Items);
        Assert.Empty(session.Reader.Reads);
    });

    [Fact]
    public Task ImmediateAndSlowCancellationHideActionsAndPermitAnotherRead() => WithPanel(async (window, panel, session) =>
    {
        var open = Get<Button>(panel, "OpenArchive");
        var stop = Get<Button>(panel, "StopRead");
        var progress = Get<TextBlock>(panel, "Reading");
        Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(open)));
        panel.Open("instant.zip");
        Assert.True(progress.IsVisible);
        Assert.Equal(0d, progress.Opacity);
        Assert.False(stop.IsVisible);
        Escape(open);
        Assert.Equal(UiText.Cancelled, Summary(panel));
        Assert.False(progress.IsVisible);
        Assert.True(Get<Button>(panel, "Recheck").IsEffectivelyEnabled);
        panel.Open("slow.zip");
        await UntilAsync(() => stop.IsEffectivelyVisible && progress.Opacity == 1);
        Frame(window);
        var reads = session.Reader.Reads.ToArray();
        var slow = Assert.Single(reads, request => request.Name == "slow.zip");
        Assert.True(stop.Focus());
        Escape(stop);
        await UntilAsync(() => slow.Token.IsCancellationRequested);
        Assert.Equal(UiText.Cancelled, Summary(panel));
        Assert.False(stop.IsVisible);
        foreach (var request in reads) request.Completion.SetResult(Result("stale"));
        while (session.Reader.Reads.TryDequeue(out _)) { }

        Click(panel, "Recheck");
        var retry = await session.Reader.NextAsync("slow.zip");
        retry.Completion.SetException(new TimeoutException());
        await UntilAsync(() => Summary(panel) == UiText.PkgTimeout);
        Assert.False(Get<StackPanel>(panel, "Report").IsVisible);
        Click(panel, "Recheck");
        var restored = await session.Reader.NextAsync("slow.zip");
        restored.Completion.SetResult(Result("Ok"));
        await UntilAsync(() => Title(panel) == "Ok");
        Escape(open);
        Assert.False(Get<StackPanel>(panel, "Report").IsVisible);
        Assert.False(Get<Button>(panel, "CloseArchive").IsVisible);
        Assert.True(string.IsNullOrEmpty(Title(panel)));
        Assert.Equal(UiText.InspectTip, Summary(panel));
    });

    [Fact]
    public Task TwoViewsShareOnlyPendingWorkAndRecheckTheInstallationAfterAChange() => WithPanel(async (window, panel, session) =>
    {
        var other = new GameArchivePanel { DataContext = session };
        try
        {
            other.Bind(session, session.State);
            panel.Open("shared.zip");
            var original = await session.Reader.NextAsync("shared.zip");
            other.Open("shared.zip");
            panel.Bind(null, null);
            Assert.False(original.Token.IsCancellationRequested);
            Assert.False(panel.IsVisible);
            other.Bind(null, null);
            await UntilAsync(() => original.Token.IsCancellationRequested);
            Assert.Empty(session.Reader.Reads);
            panel.Bind(session, session.State);
            var resumed = await session.Reader.NextAsync("shared.zip");
            original.Completion.SetResult(Result("Abandoned"));
            resumed.Completion.SetResult(Result("Active"));
            await UntilAsync(() => Title(panel) == "Active");
            for (var i = 0; i < 50; i++)
            {
                panel.Bind(null, null);
                Assert.True(string.IsNullOrEmpty(Title(panel)));
                panel.Bind(session, session.State);
                Assert.Equal("Active", Title(panel));
                Assert.False(Get<TextBlock>(panel, "Reading").IsVisible);
            }

            Frame(window);
            Assert.Empty(session.Reader.Reads);
            await session.CheckAsync("different-root", force: true);
            panel.Bind(session, session.State);
            Assert.True(string.IsNullOrEmpty(Title(panel)));
            Assert.False(Get<StackPanel>(panel, "Report").IsVisible);
            Assert.Equal(UiText.PkgRefresh, Summary(panel));
            Click(panel, "Recheck");
            var check = await session.Reader.NextAsync("shared.zip");
            var replacement = new Session();
            panel.Bind(replacement, replacement.State);
            await UntilAsync(() => check.Token.IsCancellationRequested);
            check.Completion.SetResult(Result("Wrong game"));
            await WindowHost.Flush();
            Assert.True(string.IsNullOrEmpty(Title(panel)));
            Assert.False(Get<Button>(panel, "Recheck").IsVisible);
        }
        finally
        {
            other.Bind(null, null);
        }
    });

    [Fact]
    public Task LargeListsStayVirtualAndOnlyShowRelatedNamesForTheirOwnRow() => WithPanel(async (window, panel, session) =>
    {
        var rows = Enumerable.Range(0, 20000)
            .Select(i => new ArchiveInspectionLine(i, $"Dir/{i:D5}.lua", $"Autorun/{i:D5}.lua", i, "Lua",
                ArchiveSection.Destinations, "Script", null))
            .Append(new ArchiveInspectionLine(20000, "same", null, 7, "Check", ArchiveSection.Review, "Conflict", null)
            {
                RelatedOrdinal = 20001,
                RelatedName = "same",
            })
            .Append(new ArchiveInspectionLine(20001, "same", null, 8, "Check", ArchiveSection.Review, "Conflict", null)
            {
                RelatedOrdinal = 20000,
                RelatedName = "same",
            }).ToImmutableArray();
        panel.Open("big.zip");
        var read = await session.Reader.NextAsync("big.zip");
        read.Completion.SetResult(Result("Big", list: rows));
        var entries = Get<ListBox>(panel, "Entries");
        await UntilAsync(() => entries.ItemCount == rows.Length);
        Frame(window);
        Assert.InRange(entries.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 100);
        var search = Get<TextBox>(panel, "FindEntry");
        Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(search)));
        search.Text = "  DIR   19999    AUTORUN ";
        await UntilAsync(() => entries.ItemCount == 1);
        entries.SelectedIndex = 0;
        Assert.Same(rows[19999], entries.SelectedItem);
        Assert.Contains("Autorun/19999.lua", Get<SelectableTextBlock>(panel, "Target").Text);
        search.Text = "19999  19998";
        await UntilAsync(() => entries.ItemCount == 0);
        Assert.True(Get<TextBlock>(panel, "Nothing").IsVisible);
        Assert.False(Get<StackPanel>(panel, "Selection").IsVisible);
        search.Text = string.Empty;
        Get<ComboBox>(panel, "Sections").SelectedIndex = 3;
        await UntilAsync(() => entries.ItemCount == 2);
        entries.SelectedIndex = 0;
        Assert.Contains("#20001", Get<SelectableTextBlock>(panel, "Origin").Text);
        var other = Get<SelectableTextBlock>(panel, "Related");
        Assert.Contains("#20002", other.Text);
        Assert.Contains("same", other.Text);
        Assert.False(Get<SelectableTextBlock>(panel, "Target").IsVisible);
        Click(panel, "CloseArchive");
        Frame(window);
        Assert.Equal(0, entries.ItemCount);
        Assert.True(string.IsNullOrEmpty(other.Text));
        Assert.False(Get<StackPanel>(panel, "Selection").IsVisible);
    });

    [Fact]
    public Task CoverIsExplicitAndFailureDoesNotChangeTheReadResult() => WithPanel(async (window, panel, session) =>
    {
        var calls = 0;
        using var pixel = new SKBitmap(24, 16);
        pixel.Erase(SKColors.SeaGreen);
        using var png = pixel.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = png.ToArray();
        var cover = new ArchiveCover("cover.png", _ => ValueTask.FromResult<ReadOnlyMemory<byte>>(
            Interlocked.Increment(ref calls) == 1 ? new byte[] { 3, 4 } : bytes));
        panel.Open("art.zip");
        var read = await session.Reader.NextAsync("art.zip");
        read.Completion.SetResult(Result("Art", cover, new Uri("https://example.invalid/view?q=hidden")));
        var show = Get<Button>(panel, "ShowCover");
        var notice = Get<TextBlock>(panel, "DecorationNotice");
        var image = Get<Image>(panel, "Artwork");
        await UntilAsync(() => show.IsEffectivelyVisible && show.IsEffectivelyEnabled);
        Frame(window);
        var visit = Get<Button>(panel, "Visit");
        Assert.True(visit.IsVisible);
        var label = AutomationProperties.GetName(visit);
        Assert.Contains("example.invalid", label);
        Assert.DoesNotContain("hidden", label!);
        Assert.Equal(0, Volatile.Read(ref calls));
        Click(panel, "ShowCover");
        await UntilAsync(() => notice.IsVisible);
        Assert.Equal(UiText.PkgCoverError, notice.Text);
        Assert.Equal("Read Art", Summary(panel));
        Assert.Null(image.Source);
        Assert.Equal(1, Volatile.Read(ref calls));
        Click(panel, "ShowCover");
        await UntilAsync(() => image.Source is not null);
        Frame(window);
        Assert.False(show.IsVisible);
        Assert.False(notice.IsVisible);
        Assert.Equal(2, Volatile.Read(ref calls));
        Assert.Equal("Read Art", Summary(panel));
        panel.Bind(null, null);
        Assert.Null(image.Source);
        panel.Bind(session, session.State);
        Assert.Null(image.Source);
        Assert.False(notice.IsVisible);
        Assert.True(show.IsVisible);
        Assert.Equal(2, Volatile.Read(ref calls));
        Assert.Empty(session.Reader.Reads);
    });

    [Fact]
    public Task AHiddenCoverCannotOverwriteAnotherSelectionAndCredentialsAreNotOffered() => WithPanel(async (window, panel, session) =>
    {
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<ReadOnlyMemory<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cover = new ArchiveCover("slow.jpg", token =>
        {
            entered.TrySetResult(token);
            return new ValueTask<ReadOnlyMemory<byte>>(pending.Task);
        });
        panel.Open("first.zip");
        var initial = await session.Reader.NextAsync("first.zip");
        initial.Completion.SetResult(Result("First", cover, new Uri("https://user:secret@example.invalid/")));
        await UntilAsync(() => Title(panel) == "First");
        var visit = Get<Button>(panel, "Visit");
        Assert.False(visit.IsVisible);
        Click(panel, "ShowCover");
        var token = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(Get<Button>(panel, "ShowCover").IsEnabled);
        panel.Open("second.zip");
        var next = await session.Reader.NextAsync("second.zip");
        await UntilAsync(() => token.IsCancellationRequested);
        next.Completion.SetResult(Result("Second", site: new Uri("file:///blocked")));
        await UntilAsync(() => Title(panel) == "Second");
        pending.SetException(new InvalidDataException());
        await WindowHost.Flush();
        Frame(window);
        Assert.False(visit.IsVisible);
        Assert.False(Get<TextBlock>(panel, "DecorationNotice").IsVisible);
        Assert.Null(Get<Image>(panel, "Artwork").Source);
        Assert.Equal("Read Second", Summary(panel));
        Assert.False(Get<Button>(panel, "ShowCover").IsVisible);
    });

    private static ArchiveInspection Result(string title, ArchiveCover? cover = null, Uri? site = null,
        ImmutableArray<ArchiveInspectionLine> list = default)
    {
        if (list.IsDefault) list = [new ArchiveInspectionLine(0, "main", "target", 1, "Lua", ArchiveSection.Destinations, "script", null)];

        return new ArchiveInspection
        {
            Name = title,
            Status = "Read " + title,
            Complete = true,
            ReasonCode = "fixture",
            DeclaredCount = list.Length,
            Lines = list,
            Homepage = site,
            Cover = cover,
        };
    }

    private async Task WithPanel(Func<Window, GameArchivePanel, Session, Task> check)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var session = new Session();
            var panel = new GameArchivePanel { DataContext = session };
            var window = new Window { Width = 840, Height = 900, Content = panel };
            try
            {
                window.Show();
                panel.Bind(session, session.State);
                Frame(window);
                await check(window, panel, session);
            }
            finally
            {
                Click(panel, "CloseArchive");
                panel.Bind(null, null);
                window.Close();
            }
        });
    }

    private static void Click(GameArchivePanel panel, string name)
    {
        var button = Get<Button>(panel, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Escape(Button target) =>
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = target });

    private static T Get<T>(GameArchivePanel panel, string name) where T : Control =>
        panel.FindControl<T>(name) ?? throw new InvalidOperationException(name);

    private static string? Title(GameArchivePanel panel) => Get<TextBlock>(panel, "PackageName").Text;
    private static string? Summary(GameArchivePanel panel) => Get<TextBlock>(panel, "Summary").Text;

    private static async Task UntilAsync(Func<bool> ready)
    {
        var clock = Stopwatch.StartNew();
        while (!ready() && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(10);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        Assert.True(ready());
    }

    private static void Frame(Window window)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
    }
}
