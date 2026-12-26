using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Controls;
using NexusMods.Sdk.Localization;
using ArchiveSnapshotData = NexusMods.Abstractions.Games.ArchiveInspection;

namespace NexusMods.App.UI.Pages.MyGames;

/// <summary>One independent selection per visible card. No access to a loadout or the library queue.</summary>
public sealed partial class GameArchivePanel : UserControl
{
    private readonly ReadIndicator _indicator;
    private GameArchiveSource? _source;
    private GamePreviewSession? _active;
    private ArchiveSnapshotData? _current;
    private string? _path;
    private Guid _resume;
    private long _generation;
    private long _selection;
    private bool _resumeRead;
    private bool _picking;
    private CancellationTokenSource? _request;

    public GameArchivePanel()
    {
        InitializeComponent();
        _indicator = new ReadIndicator(Reading, Reveal);
        OpenArchive.Click += (_, _) => UiOperation.Inspect(this, PickAsync);
        Recheck.Click += (_, _) =>
        {
            if (_request is null && _path != null && !_picking) Open(_path);
        };
        CloseArchive.Click += (_, _) => CloseFile();
        StopRead.Click += (_, _) => Cancel();
        Sections.SelectionChanged += (_, _) => FilterEntries();
        FindEntry.TextChanged += (_, _) => FilterEntries();
        Entries.SelectionChanged += (_, _) => ShowEntry();
        ShowCover.Click += (_, _) => UiOperation.Inspect(this, FetchCoverAsync);
        Visit.Click += (_, _) => UiOperation.Inspect(this, OpenWebsiteAsync);
        AddHandler(KeyDownEvent, OnEscape, RoutingStrategies.Tunnel);
    }

    internal void Bind(GamePreviewSession? session, InspectionState? state)
    {
        var source = session?.Archives;
        IsVisible = source is not null;
        if (source is null || state is null)
        {
            if (_active is not null) Leave();
            return;
        }

        if (!ReferenceEquals(_source, source))
        {
            CloseFile();
            _source = source;
            AutomationProperties.SetName(OpenArchive, $"{UiText.InspectOpen} · {session!.Card.DisplayName}");
        }

        var entering = _active is null;
        _active = session;
        if (_generation != state.Generation)
        {
            _generation = state.Generation;
            if (_path is not null || _picking)
            {
                Invalidate();
                Summary.Text = UiText.PkgRefresh;
            }
        }
        else if (entering && _path is null)
        {
            Summary.Text = UiText.InspectTip;
        }
        else if (entering && _path != null)
        {
            if (_resumeRead && Ready) Open(_path);
            else if (ArchiveSnapshot.Recall(_resume) is { } report) ShowReport(report, historical: true);
            else Summary.Text = UiText.PkgRefresh;
        }

        UpdateActions();
    }

    private void Leave()
    {
        _active = null;
        var retry = _request is not null;
        var remembered = _current?.Id ?? Guid.Empty;
        _resume = Guid.Empty;
        if (_current is { Complete: true } report) ArchiveSnapshot.Remember(report);
        Invalidate();
        _resumeRead = retry;
        _resume = remembered;
        Summary.Text = null;
    }

    private void Invalidate()
    {
        ++_selection;
        _picking = false;
        ArchiveSnapshot.Forget(_resume);
        _resume = Guid.Empty;
        _resumeRead = false;
        var pending = _request;
        _request = null;
        pending?.Cancel();
        _indicator.Update(false);
        ClearReport();
    }

    private void CloseFile()
    {
        if (_current is { } report) ArchiveSnapshot.Forget(report.Id);
        Invalidate();
        _path = null;
        Summary.Text = UiText.InspectTip;
        UpdateActions();
    }

    private void OnEscape(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Escape || _active is null || _picking || _path is null) return;
        args.Handled = true;
        if (_request is not null || _coverRequest is not null) Cancel();
        else CloseFile();
    }

    private void Cancel()
    {
        if (_coverRequest is not null)
        {
            ClearCover();
            UpdateActions();
        }
        else if (_request is not null)
        {
            Invalidate();
            Summary.Text = UiText.Cancelled;
            UpdateActions();
        }
    }

    private bool Ready => _active is { State.Reading: false } session && session.State.Generation == _generation;

    private void UpdateActions()
    {
        var available = Ready && !_picking;
        OpenArchive.IsEnabled = available;
        CloseArchive.IsVisible = _path is not null;
        CloseArchive.IsEnabled = !_picking;
        Recheck.IsVisible = _path is not null && _request is null && _coverRequest is null;
        Recheck.IsEnabled = available;
        ShowCover.IsEnabled = available && _coverRequest is null;
        Visit.IsEnabled = available && !_openingLink && _coverRequest is null;
    }

    private void Reveal(bool show)
    {
        var restore = !show && StopRead.IsFocused;
        StopRead.IsVisible = show;
        if (restore && OpenArchive.IsEffectivelyEnabled) OpenArchive.Focus();
    }

    private async Task PickAsync()
    {
        if (!Ready || _picking || TopLevel.GetTopLevel(this) is not { } top) return;
        var epoch = _selection;
        _picking = true;
        UpdateActions();
        string? path;
        try
        {
            var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = false,
                Title = UiText.InspectOpen,
                FileTypeFilter = [new FilePickerFileType(UiText.ArchiveFilter) { Patterns = ["*.zip", "*.7z"] }],
            }).ConfigureAwait(true);
            using var selected = files.Count == 0 ? null : files[0];
            path = selected?.TryGetLocalPath();
            if (selected != null && path == null && epoch == _selection) Summary.Text = UiText.ReadArchive;
        }
        catch (Exception ex) when (Expected(ex))
        {
            if (epoch == _selection) Summary.Text = UiText.ReadArchive;
            return;
        }
        finally
        {
            if (_selection == epoch)
            {
                _picking = false;
                UpdateActions();
            }
        }

        if (path != null && _selection == epoch) Open(path);
    }

    internal void Open(string localPath)
    {
        if (!Ready || _picking || _source is not { } source) return;
        Invalidate();
        _path = localPath;
        var request = new CancellationTokenSource();
        _request = request;
        Summary.Text = null;
        _indicator.Update(true);
        UpdateActions();
        UiOperation.Inspect(this, () => ReadAsync(source, localPath, request));
    }

    private async Task ReadAsync(GameArchiveSource source, string path, CancellationTokenSource request)
    {
        try
        {
            var report = await source.ReadAsync(path, _generation, request.Token).ConfigureAwait(true);
            if (ReferenceEquals(request, _request) && Ready) ShowReport(report);
        }
        catch (Exception error) when (Expected(error))
        {
            if (ReferenceEquals(request, _request) && Ready)
                Summary.Text = error is TimeoutException ? UiText.PkgTimeout : UiText.ReadFailed;
        }
        finally
        {
            request.Dispose();
            if (ReferenceEquals(request, _request))
            {
                _request = null;
                _indicator.Update(false);
                UpdateActions();
            }
        }
    }

    private static bool Expected(Exception error) => error is IOException or UnauthorizedAccessException or
        System.Security.SecurityException or NotSupportedException or InvalidOperationException or ArgumentException or
        InvalidDataException or OperationCanceledException or TimeoutException or System.ComponentModel.Win32Exception;
}
