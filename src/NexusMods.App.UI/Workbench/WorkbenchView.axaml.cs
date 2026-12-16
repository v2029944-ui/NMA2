using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.App.UI.Windows;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

public partial class WorkbenchView : UserControl
{
    private enum Tab { Scan, Points, About, Versions, Account }
    private enum Operation { None, Scan, Import, Save, Restore, Delete, Export, Versions, ReadVersions, Account }
    private Tab _tab;
    private Operation _busy;
    private CancellationTokenSource? _cancellation;
    private MainWindowViewModel? _owner;
    private ProfileActions? _profiles;
    private ILogger<WorkbenchView>? _log;
    private bool _loaded;
    private bool _refreshingProfiles;

    private ProfileOption? Selected => ProfilePicker.SelectedItem as ProfileOption;
    private ProfileOption? Point => PointList.SelectedItem as ProfileOption;
    private Window? Host => TopLevel.GetTopLevel(this) as Window;
    internal bool IsMutating => _busy is Operation.Import or Operation.Save or Operation.Restore or Operation.Delete or Operation.Versions;

    public WorkbenchView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, DragOver);
        AddHandler(DragDrop.DropEvent, Dropped);
        _loaded = true;
        SizeChanged += (_, _) => AdjustHeight();
        DetachedFromVisualTree += (_, _) =>
        {
            _comparisonCancellation?.Cancel();
            StopPreviews();
            DetachAccount();
        };
    }

    internal void Connect(MainWindowViewModel owner)
    {
        if (ReferenceEquals(_owner, owner)) return;
        _owner = owner;
        _log = owner.Services.GetRequiredService<ILogger<WorkbenchView>>();
        _profiles = new ProfileActions(owner.Services);
        _catalog = VersionCatalog.For(owner.Services);
        _artwork = ModArtwork.For(owner.Services);
        AttachAccount(owner.Services);
        Enter();
    }

    internal void Enter(LoadoutId? preferred = null)
    {
        IsVisible = true;
        RefreshProfiles(preferred ?? Selected?.Id);
        ChangeTab(_tab);
    }

    private void RefreshProfiles(LoadoutId? preferred = null, LoadoutId? preferredPoint = null)
    {
        if (_profiles is null) return;
        _refreshingProfiles = true;
        try
        {
            var profiles = _profiles.ReadProfiles();
            var visible = profiles.Where(p => !p.IsCheckpoint).ToArray();
            var points = profiles.Where(p => p.IsCheckpoint).ToArray();
            var currentPoint = preferredPoint ?? Point?.Id;
            ProfilePicker.ItemsSource = visible;
            ProfilePicker.SelectedItem = visible.FirstOrDefault(p => p.Id == preferred) ?? visible.FirstOrDefault();
            ProfilePicker.IsVisible = visible.Length != 0;
            AddGameButton.IsVisible = visible.Length == 0;
            ProfileNav.IsVisible = visible.Length != 0;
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

    private void Navigate(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string target } || _busy != Operation.None || DialogOpen) return;
        if (Enum.TryParse<Tab>(target, out var tab))
        {
            ChangeTab(tab);
            return;
        }
        if (Enum.TryParse<ManagerPages.Target>(target, out var page)) GoToManager(page);
    }

    private void GoToManager(ManagerPages.Target page)
    {
        if (_owner == null) return;
        try
        {
            ManagerPages.Open(_owner.WorkspaceController, page, Selected?.Id);
            IsVisible = false;
            StopPreviews();
            _comparisonCancellation?.Cancel();
            NoticePanel.IsVisible = false;
        }
        catch (Exception e)
        {
            Failure(e, UiText.SessionFailed);
        }
    }

    private void ChangeTab(Tab tab, bool reload = true)
    {
        _tool = VersionTool.None;
        if (_tab == Tab.Versions && tab != _tab) StopPreviews();
        if (_tab == Tab.Account && tab != _tab) ClearEntry();
        if (tab == Tab.Account) DisplayAccount();
        _tab = tab;
        NoticePanel.IsVisible = false;
        if (tab == Tab.Points) RefreshProfiles(Selected?.Id);
        else _comparisonCancellation?.Cancel();
        UpdateControls();
        if (tab == Tab.Account && _settings?.ReadFailed == true) Notify(UiText.AccountReadFail, true);
        if (tab == Tab.Versions && reload) _ = ReadVersionsAsync();
    }

    private void UpdateControls()
    {
        if (!_loaded) return;
        var idle = _busy == Operation.None;
        var hasQueue = _files.Count > 0;
        var account = _tab == Tab.Account;
        NavAccount.Classes.Set("active", account);
        ProfileAccountLink.IsEnabled = NavAccount.IsEnabled = AccountView.IsEnabled = idle;
        AccountView.IsVisible = account;
        ProfilePicker.IsVisible = !account && Selected != null;
        AddGameButton.IsVisible = !account && Selected == null && (!hasQueue || _tab != Tab.Scan);
        var scan = _tab == Tab.Scan;
        var idx = QueueList.SelectedIndex;
        NavArchiveCheck.Classes.Set("active", scan);
        NavCheckpoints.Classes.Set("active", _tab == Tab.Points);
        NavVersions.Classes.Set("active", _tab == Tab.Versions);
        NavAbout.Classes.Set("active", _tab == Tab.About);
        SideNav.IsEnabled = NavAbout.IsEnabled = NavSettings.IsEnabled = idle;
        ProfilePicker.IsEnabled = AddGameButton.IsEnabled = idle;
        PageHeading.Text = _tab switch { Tab.Scan => UiText.ArchiveCheck, Tab.Points => UiText.Checkpoints, Tab.Versions => UiText.VTitle, Tab.Account => UiText.AccountTitle, _ => UiText.About };
        PageDescription.Text = _tab switch { Tab.Scan => UiText.ReviewSubtitle, Tab.Points => UiText.PointInfo, Tab.Versions => UiText.VDescription, Tab.Account => UiText.AccountSubtitle, _ => UiText.AboutInfo };
        PageDescription.IsVisible = _tab != Tab.About;
        PointsView.IsVisible = _tab == Tab.Points;
        VersionsView.IsVisible = _tab == Tab.Versions && _tool == VersionTool.None;
        VersionTools.IsVisible = _tab == Tab.Versions && _tool != VersionTool.None;
        VersionTools.IsEnabled = idle;
        VersionsView.IsEnabled = idle;
        AboutView.IsVisible = _tab == Tab.About;
        EmptyView.IsVisible = scan && !hasQueue;
        ScanView.IsVisible = scan && hasQueue;
        ImportBar.IsVisible = ScanView.IsVisible && idle;
        BusyPanel.IsVisible = !idle;
        AddButton.IsEnabled = idle && _files.Count < ArchiveReview.MaxCount;
        ClearButton.IsEnabled = idle && hasQueue;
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
        CreatePointButton.IsEnabled = PointName.IsEnabled = idle && Selected != null;
        PointList.IsEnabled = idle;
        DeletePointButton.IsEnabled = RestorePointButton.IsEnabled = idle && Point != null;
        AdjustHeight();
    }

    private void AdjustHeight()
    {
        Classes.Set("dense", ProfileNav.IsVisible && Bounds.Height < 810);
        Classes.Set("narrow", Bounds.Width < 1130);
        ConfirmationScroll.MaxHeight = Math.Clamp(Bounds.Height - 320, 160, 510);
        VersionSearch.Watermark = Bounds.Width < 1050 ? UiText.RSearchShort : UiText.VSearch;
        var stacked = Bounds.Width < 1070;
        Grid.SetColumnSpan(ModLeft, stacked ? 2 : 1);
        Grid.SetColumnSpan(ModRight, stacked ? 2 : 1);
        Grid.SetColumn(ModRight, stacked ? 0 : 1);
        Grid.SetRow(ModRight, stacked ? 1 : 0);
        Grid.SetColumnSpan(IdentityColumn, stacked ? 2 : 1);
        Grid.SetColumnSpan(UpdateColumn, stacked ? 2 : 1);
        Grid.SetColumn(UpdateColumn, stacked ? 0 : 1);
        Grid.SetRow(UpdateColumn, stacked ? 1 : 0);
        Classes.Set("medium", Bounds.Width < 1240);
        var compact = Bounds.Height < 700 || NoticePanel.IsVisible;
        PageDescription.IsVisible = _tab != Tab.About && (!compact || !ScanView.IsVisible);
        ReviewHint.IsVisible = !compact || _report is { } r && r.Totals.Count > r.Findings.Length;
    }

    private void ProfileChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshingProfiles) return;
        _tool = VersionTool.None;
        UpdateControls();
        if (_loaded && _tab == Tab.Versions && IsVisible) _ = ReadVersionsAsync();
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
        _log?.LogWarning(ex, "Workbench action failed during {Operation}", _busy);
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
            if (operation == Operation.Account) _ = CheckIfDueAsync();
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

    internal bool DeferCloseIfBusy(Action retryClose)
    {
        if (IsMutating || _busy is Operation.ReadVersions or Operation.Account || _reading > 0 || _purging)
        {
            Notify(UiText.WaitBeforeClose, error: true);
            return true;
        }

        // A network check may still be using the database. Let it unwind before closing.
        if (_scheduledCall == null) return false;
        _retryClose ??= retryClose;
        _scheduledCall.Cancel();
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
        if (_tab == Tab.Account) return false;
        if (e.Key == Key.O)
        {
            Pick(this, new RoutedEventArgs());
            return true;
        }
        if (e.Key == Key.Enter && _files.Count > 0 && _tab == Tab.Scan)
        {
            _ = CheckAsync();
            return true;
        }
        return false;
    }

    private void TitlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2) ToggleMaximize(sender, e);
        else Host?.BeginMoveDrag(e);
    }

    private void MinimizeWindow(object? sender, RoutedEventArgs e)
    {
        if (Host is { } window) window.WindowState = WindowState.Minimized;
    }

    private void ToggleMaximize(object? sender, RoutedEventArgs e)
    {
        if (Host is { } window)
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void CloseWindow(object? sender, RoutedEventArgs e) => Host?.Close();
}
