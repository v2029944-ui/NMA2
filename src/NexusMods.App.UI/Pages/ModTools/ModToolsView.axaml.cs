using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.Workbench;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Sdk.Icons;

namespace NexusMods.App.UI.Pages.ModTools;

public partial class ModToolsView : UserControl
{
    private enum Operation { None, Scan, Import, Save, Restore, Delete, Export, Versions, ReadVersions, Account }
    private ModTool _tab;
    private ModToolsSession _session = null!;
    private LoadoutId? _pinnedProfile;
    internal bool CanLeave => _busy == Operation.None && !DialogOpen;
    internal bool ChangingAccount => _busy == Operation.Account;
    internal bool CanRelease => _busy == Operation.None && _reading == 0;
    private Operation _busy;
    private CancellationTokenSource? _cancellation;
    private ProfileActions? _profiles;
    private ILogger<ModToolsView>? _log;
    private bool _loaded;
    private bool _refreshingProfiles;

    private ProfileOption? Selected => ProfilePicker.SelectedItem as ProfileOption;
    private ProfileOption? Point => PointList.SelectedItem as ProfileOption;
    private Window? Host => TopLevel.GetTopLevel(this) as Window;
    internal bool IsMutating => _busy is Operation.Import or Operation.Save or Operation.Restore or Operation.Delete or Operation.Versions;

    public ModToolsView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, DragOver);
        AddHandler(DragDrop.DropEvent, Dropped);
        _loaded = true;
        SizeChanged += (_, _) => AdjustHeight();
    }

    internal void Leave()
    {
        _comparisonCancellation?.Cancel();
        StopPreviews();
        if (ConfirmPanel.IsVisible) CloseConfirmation();
        if (_tab == ModTool.Account) DetachAccount();
    }

    internal void Connect(MainWindowViewModel owner, ModToolsSession session)
    {
        if (ReferenceEquals(_session, session)) return;
        _session = session;
        _log = owner.Services.GetRequiredService<ILogger<ModToolsView>>();
        _profiles = new ProfileActions(owner.Services);
        _catalog = VersionCatalog.For(owner.Services);
        _artwork = ModArtwork.For(owner.Services);
        AttachAccount(owner.Services);
    }

    internal void Enter(ModToolContext page, Action<ModToolsView>? request)
    {
        if (!CanLeave) return;
        _pinnedProfile = page.Profile;
        _tab = page.Tool;
        _tool = VersionTool.None;
        NoticePanel.IsVisible = false;
        PageHeading.Title = page.Presentation().Title;
        PageHeading.Icon = _tab switch
        {
            ModTool.Scan => IconValues.PictogramHealth,
            ModTool.Points => IconValues.PictogramCollection3D,
            ModTool.Versions => IconValues.PictogramBox2,
            ModTool.Account => IconValues.PictogramSettings,
            _ => IconValues.Info,
        };
        if (_tab == ModTool.Account) DisplayAccount();
        else if (_tab != ModTool.About) RefreshProfiles(_pinnedProfile ?? _session.HomeProfile);
        if (_tab == ModTool.Scan)
        {
            var (files, report, selection) = _session.ArchiveQueue;
            _files.Clear();
            _files.AddRange(files);
            SetReport(report, selection);
        }
        UpdateControls();
        if (_tab == ModTool.Account && _settings?.ReadFailed == true) Notify(UiText.AccountReadFail, true);
        if (request != null) request(this);
        else if (_tab == ModTool.Versions) _ = ReadVersionsAsync();
    }

    private void RefreshProfiles(LoadoutId? preferred = null, LoadoutId? preferredPoint = null)
    {
        if (_profiles is null) return;
        _refreshingProfiles = true;
        try
        {
            var profiles = _profiles.ReadProfiles();
            var visible = profiles.Where(p => !p.IsCheckpoint).ToArray();
            var profile = visible.FirstOrDefault(p => p.Id == (_pinnedProfile ?? preferred));
            if (_pinnedProfile == null) profile ??= visible.FirstOrDefault();
            var points = profiles.Where(p => p.IsCheckpoint && (_pinnedProfile == null || p.Game == profile?.Game)).ToArray();
            var currentPoint = preferredPoint ?? Point?.Id;
            ProfilePicker.ItemsSource = visible;
            ProfilePicker.SelectedItem = profile;
            if (_pinnedProfile == null) _session.HomeProfile = profile?.Id;
            PointList.ItemsSource = points;
            PointList.SelectedItem = points.FirstOrDefault(p => p.Id == currentPoint) ?? points.FirstOrDefault();
            PointsEmpty.IsVisible = points.Length == 0;
            PointLayout.IsVisible = !PointsEmpty.IsVisible;
            RefreshComparison();
        }
        catch (Exception e)
        {
            Failure(e, UiText.SessionFailed);
        }
        finally { _refreshingProfiles = false; }
    }

    private void AddGame(object? sender, RoutedEventArgs e)
    {
        if (CanLeave && Host is MainWindow window) window.OpenMyGames();
    }

    private void UpdateControls()
    {
        if (!_loaded) return;
        var idle = _busy == Operation.None;
        var hasQueue = _files.Count > 0;
        var account = _tab == ModTool.Account;
        var profiles = _tab is ModTool.Scan or ModTool.Points or ModTool.Versions;
        var scan = _tab == ModTool.Scan;
        var idx = QueueList.SelectedIndex;
        AccountView.IsEnabled = idle;
        AccountView.IsVisible = account;
        ProfilePicker.IsVisible = profiles && !_pinnedProfile.HasValue && Selected != null;
        AddGameButton.IsVisible = profiles && Selected == null && (!hasQueue || !scan);
        ProfilePicker.IsEnabled = AddGameButton.IsEnabled = idle;
        PointsView.IsVisible = _tab == ModTool.Points;
        VersionsView.IsVisible = _tab == ModTool.Versions && _tool == VersionTool.None;
        VersionTools.IsVisible = _tab == ModTool.Versions && _tool != VersionTool.None;
        VersionTools.IsEnabled = idle;
        VersionsView.IsEnabled = idle;
        AboutView.IsVisible = _tab == ModTool.About;
        EmptyView.IsVisible = scan && !hasQueue;
        ScanView.IsVisible = scan && hasQueue;
        ImportBar.IsVisible = ScanView.IsVisible && idle;
        BusyPanel.IsVisible = !idle;
        AddButton.IsEnabled = idle && _files.Count < ArchiveReview.MaxCount;
        ClearButton.IsEnabled = idle && hasQueue;
        UpButton.IsVisible = DownButton.IsVisible = RemoveButton.IsVisible = _files.Count > 1;
        UpButton.IsEnabled = idle && idx > 0;
        DownButton.IsEnabled = idle && idx >= 0 && idx < _files.Count - 1;
        RemoveButton.IsEnabled = idle && idx >= 0;
        RescanButton.IsEnabled = idle && hasQueue;
        ExportButton.IsEnabled = idle && _report != null;
        SearchBox.IsEnabled = Filters.IsEnabled = _report != null;
        QueueToLibrary.IsEnabled = idle && _report?.CanImport == true;
        ImportButton.Content = Selected == null ? UiText.AddGame : UiText.ImportCopy;
        ImportButton.IsEnabled = idle && (Selected == null || _report?.CanImport == true);
        ImportDescription.Text = _report?.Totals.Errors > 0 ? UiText.Blocking : Selected == null ? UiText.NoProfile : UiText.NotApplied;
        CreatePointBar.IsVisible = Selected != null;
        PointActions.IsVisible = Point != null;
        PointsEmpty.Text = Selected == null ? UiText.PointAddGame : UiText.PointEmpty;
        CreatePointButton.IsEnabled = PointName.IsEnabled = idle && Selected != null;
        PointList.IsEnabled = idle;
        DeletePointButton.IsEnabled = RestorePointButton.IsEnabled = idle && Point != null;
        AdjustHeight();
    }

    private void AdjustHeight()
    {
        Classes.Set("compact", Bounds.Width < 766);
        Classes.Set("narrow", Bounds.Width < 835);
        ConfirmationScroll.MaxHeight = Math.Clamp(Bounds.Height - 320, 160, 510);
        VersionSearch.Watermark = Bounds.Width < 800 ? UiText.RSearchShort : UiText.VSearch;
        var stacked = Bounds.Width < 830;
        Grid.SetColumnSpan(ModLeft, stacked ? 2 : 1);
        Grid.SetColumnSpan(ModRight, stacked ? 2 : 1);
        Grid.SetColumn(ModRight, stacked ? 0 : 1);
        Grid.SetRow(ModRight, stacked ? 1 : 0);
        Grid.SetColumnSpan(IdentityColumn, stacked ? 2 : 1);
        Grid.SetColumnSpan(UpdateColumn, stacked ? 2 : 1);
        Grid.SetColumn(UpdateColumn, stacked ? 0 : 1);
        Grid.SetRow(UpdateColumn, stacked ? 1 : 0);
        Classes.Set("medium", Bounds.Width < 942);
        var compact = Bounds.Height < 630 || NoticePanel.IsVisible;
        PageHeading.Description = _tab switch
        {
            ModTool.Scan when !compact || !ScanView.IsVisible => UiText.ReviewSubtitle,
            ModTool.Points => UiText.PointInfo,
            ModTool.Versions => UiText.VDescription,
            ModTool.Account => UiText.AccountSubtitle,
            _ => null,
        };
        ReviewHint.IsVisible = !compact || _report is { } r && r.Totals.Count > r.Findings.Length;
    }

    private void ProfileChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshingProfiles) return;
        if (_loaded && _pinnedProfile == null) _session.HomeProfile = Selected?.Id;
        _tool = VersionTool.None;
        UpdateControls();
        if (_loaded && _tab == ModTool.Versions && IsVisible) _ = ReadVersionsAsync();
        RefreshComparison();
    }

    private void PointChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateControls();
        RefreshComparison();
    }
    private void QueueChanged(object? sender, SelectionChangedEventArgs e) => UpdateControls();

    private void Notify(string text, bool error = false)
    {
        Notice.Text = text;
        NoticePanel.Background = Brush.Parse(error ? "#522F3D" : "#302C48");
        NoticePanel.IsVisible = true;
        AdjustHeight();
    }

    private void Failure(Exception ex, string message)
    {
        _log?.LogWarning(ex, "Mod tool action failed during {Operation}", _busy);
        Notify(message, error: true);
    }

    private void Dismiss(object? sender, RoutedEventArgs e)
    {
        NoticePanel.IsVisible = false;
        AdjustHeight();
    }

    private async Task Run(Operation operation, string status, Func<CancellationToken, Task> action)
    {
        if (_busy != Operation.None) return;
        using var cancel = new CancellationTokenSource();
        _busy = operation;
        _cancellation = cancel;
        BusyText.Text = status;
        BusyProgress.IsIndeterminate = true;
        CancelButton.IsVisible = operation is Operation.Scan or Operation.Import or Operation.ReadVersions or Operation.Account;
        CancelButton.IsEnabled = true;
        NoticePanel.IsVisible = false;
        UpdateControls();
        try
        {
            await action(cancel.Token);
        }
        catch (OperationCanceledException)
        {
            Notify(operation == Operation.Import ? UiText.StoppedImport : UiText.Cancelled);
        }
        catch (Exception ex)
        {
            var message = operation switch
            {
                Operation.Import when ex is InvalidDataException => UiText.Changed,
                Operation.Import => UiText.ImportFailed,
                Operation.Scan when ex is IOException or UnauthorizedAccessException && File.Exists(ArchiveReview.Engine) => UiText.ReadFailed,
                Operation.Scan => UiText.ReviewFailed,
                Operation.Versions or Operation.ReadVersions => UiText.VLoadFail,
                _ => UiText.SessionFailed,
            };
            Failure(ex, message);
        }
        finally
        {
            if (IsMutating && operation != Operation.Versions) RefreshProfiles(Selected?.Id);
            _busy = Operation.None;
            _cancellation = null;
            UpdateControls();
            _ = _session.CheckIfDueAsync();
            if (Parent == null) _session.Release(this);
        }
    }

    private void Cancel(object? sender, RoutedEventArgs e) => RequestCancellation();

    internal void RequestCancellation()
    {
        if (_busy is not (Operation.Scan or Operation.Import or Operation.ReadVersions or Operation.Account) &&
            !(_busy == Operation.Versions && _awaitingDownload)) return;
        CancelButton.IsEnabled = false;
        BusyText.Text = UiText.Stopping;
        _cancellation?.Cancel();
    }

    internal bool DeferCloseIfBusy()
    {
        if (!IsMutating && _busy is not (Operation.ReadVersions or Operation.Account) && _reading == 0) return false;
        Notify(UiText.WaitBeforeClose, error: true);
        return true;
    }

    internal bool HandleShortcut(KeyEventArgs e)
    {
        if (!IsVisible) return false;
        if (VersionShortcut(e)) return true;
        if (e.Key == Key.Escape)
        {
            if (ConfirmPanel.IsVisible) CloseConfirmation();
            else if (_busy != Operation.None) RequestCancellation();
            else if (NoticePanel.IsVisible) Dismiss(this, e);
            else if (_tool != VersionTool.None) BackToVersions(this, e);
            else return false;
            return true;
        }
        if (_busy != Operation.None || DialogOpen || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return false;
        if (_tab is not (ModTool.Scan or ModTool.Versions)) return false;
        if (e.Key == Key.O)
        {
            Pick(this, new RoutedEventArgs());
            return true;
        }
        if (e.Key == Key.Enter && _files.Count > 0 && _tab == ModTool.Scan)
        {
            _ = CheckAsync();
            return true;
        }
        return false;
    }
}
