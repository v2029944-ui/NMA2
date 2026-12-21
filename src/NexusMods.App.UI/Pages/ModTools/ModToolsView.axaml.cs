using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Sdk.Icons;

namespace NexusMods.App.UI.Pages.ModTools;

public partial class ModToolsView : UserControl
{
    private ToolPanel? _panel;
    private bool _refreshingProfiles;
    private readonly ReadIndicator _busyIndicator;
    private bool _opening;
    private ModTool _tab;
    private CancellationTokenSource? _cancellation;
    internal ModToolsSession Session { get; private set; } = null!;
    internal IServiceProvider Services { get; private set; } = null!;
    internal ILogger<ModToolsView> Log { get; private set; } = null!;
    internal ProfileActions Profiles { get; private set; } = null!;
    internal LoadoutId? PinnedProfile { get; private set; }
    internal Operation Busy { get; private set; }
    internal CancellationToken? CurrentToken => _cancellation?.Token;
    internal bool DialogOpen => ConfirmPanel.IsVisible || _panel is VersionPanel { PreviewOpen: true };
    internal bool CanLeave => Busy == Operation.None && !DialogOpen;
    internal bool ChangingAccount => Busy == Operation.Account;
    internal bool CanRelease => Busy == Operation.None && _panel?.CanRelease != false;
    internal bool IsMutating => Busy is Operation.Import or Operation.Save or Operation.Restore or Operation.Delete or Operation.Versions;
    internal ProfileOption? Selected => ProfilePicker.SelectedItem as ProfileOption;
    internal Window? Host => TopLevel.GetTopLevel(this) as Window;
    internal AccountPanel? Account => _panel as AccountPanel;
    internal VersionPanel? Versions => _panel as VersionPanel;

    public ModToolsView()
    {
        InitializeComponent();
        _busyIndicator = new ReadIndicator(BusyPanel, visible =>
        {
            BusyPanel.IsHitTestVisible = visible;
            if (_opening) CancelButton.IsVisible = visible;
            Classes.Set("opening", _opening && !visible);
        });
        AddHandler(DragDrop.DragOverEvent, DragOver);
        AddHandler(DragDrop.DropEvent, Dropped);
        SizeChanged += (_, _) => AdjustHeight();
    }

    internal void Leave(bool closing = false)
    {
        // A cached tab can be entered again before a list, detail or queue read exits.
        // These reads check cancellation before publishing. Writes keep their owner.
        if (Busy == Operation.ReadVersions)
        {
            var previous = _cancellation;
            FinishOperation();
            previous?.Cancel();
        }
        if (closing && _panel is IDisposable lifetime) lifetime.Dispose();
        else _panel?.Leave();
        if (ConfirmPanel.IsVisible) CloseConfirmation();
    }

    internal void Connect(MainWindowViewModel owner, ModToolsSession session)
    {
        if (ReferenceEquals(Session, session)) return;
        Session = session;
        Services = owner.Services;
        Log = Services.GetRequiredService<ILogger<ModToolsView>>();
        Profiles = new ProfileActions(Services);
    }

    private void CreatePanel(ModTool tool)
    {
        _panel = tool switch
        {
            ModTool.Account => new AccountPanel(),
            ModTool.Points => new CheckpointPanel(),
            ModTool.Scan => new ArchivePanel(),
            ModTool.Versions => new VersionPanel(),
            ModTool.About => new AboutPanel(),
            _ => throw new ArgumentOutOfRangeException(nameof(tool)),
        };
        _panel.Attach(this);
        PageBody.Content = _panel;
        ToolNameScope.Attach(this, _panel);
    }

    internal void Enter(ModToolContext page, Action<ModToolsView>? request)
    {
        if (!CanLeave) return;
        PinnedProfile = page.Profile;
        _tab = page.Tool;
        if (_panel == null) CreatePanel(_tab);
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

        Versions?.ResetTool();
        if (_panel is AccountPanel account) account.DisplayAccount();
        else if (_panel is AboutPanel about) about.Refresh();
        else RefreshProfiles(PinnedProfile ?? Session.HomeProfile);
        if (_panel is ArchivePanel archive) archive.RestoreQueue();
        UpdateControls();
        if (request != null) request(this);
        else Versions?.Refresh();
    }

    internal void RefreshProfiles(LoadoutId? preferred = null, LoadoutId? preferredPoint = null)
    {
        _refreshingProfiles = true;
        try
        {
            var profiles = Profiles.ReadProfiles();
            var visible = profiles.Where(p => !p.IsCheckpoint).ToArray();
            var profile = visible.FirstOrDefault(p => p.Id == (PinnedProfile ?? preferred));
            if (PinnedProfile == null) profile ??= visible.FirstOrDefault();
            ProfilePicker.ItemsSource = visible;
            ProfilePicker.SelectedItem = profile;
            if (PinnedProfile == null) Session.HomeProfile = profile?.Id;
            if (_panel is CheckpointPanel points)
                points.RefreshPoints(profiles, preferredPoint);
        }
        catch (Exception e) when (SupportDialog.CanReport(e))
        {
            Failure(e, UiText.SessionFailed);
        }
        finally { _refreshingProfiles = false; }
    }

    private void ProfileChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshingProfiles || _panel == null) return;
        if (PinnedProfile == null) Session.HomeProfile = Selected?.Id;
        Versions?.ResetTool();
        UpdateControls();
        if (IsVisible) Versions?.Refresh();
        if (_panel is CheckpointPanel points) points.RefreshComparison();
    }

    internal void ReviewLibraryUpdates(LoadoutId profile, IReadOnlySet<(EntityId File, EntityId Target)>? offers) =>
        Versions?.ReviewLibraryUpdates(profile, offers);

    internal void OpenVersions(EntityId? item, VersionHint? hint) => Versions?.OpenVersions(item, hint);
    internal void ShowReleaseNotes(EntityId item) => Versions?.ShowReleaseNotes(item);
    internal void ShowAddedVersions(EntityId item, int count) => Versions?.ShowAddedVersions(item, count);

    internal void AddGame(object? sender, RoutedEventArgs e)
    {
        if (CanLeave && Host is MainWindow window) window.OpenMyGames();
    }

    internal void UpdateControls()
    {
        if (_panel == null) return;
        var idle = Busy == Operation.None;
        var profiles = _tab is ModTool.Scan or ModTool.Points or ModTool.Versions;
        ProfilePicker.IsVisible = profiles && !PinnedProfile.HasValue && Selected != null;
        AddGameButton.IsVisible = profiles && Selected == null && _panel is not ArchivePanel { HasQueue: true };
        ProfilePicker.IsEnabled = AddGameButton.IsEnabled = idle;
        // During the initial read there are no results to cover. Keep the page at its final height.
        Grid.SetRow(BusyPanel, _opening ? 1 : 2);
        _busyIndicator.Update(!idle, _opening && CancelButton.IsEnabled);
        _panel.UpdateState(idle);
        AdjustHeight();
    }

    private void AdjustHeight()
    {
        if (_panel == null) return;
        Classes.Set("compact", Bounds.Width < 766);
        Classes.Set("narrow", Bounds.Width < 835);
        Classes.Set("medium", Bounds.Width < 942);
        ConfirmationScroll.MaxHeight = Math.Clamp(Bounds.Height - (Bounds.Width < 510 ? 172 : 124), 52, 640);
        var compact = Bounds.Height < 630 || NoticePanel.IsVisible;
        if (_panel is ArchivePanel archive) archive.AdjustHeight(compact);
        Versions?.Resize(Bounds.Width);
        Account?.Resize(Bounds.Width);
        PageHeading.Description = _tab switch
        {
            ModTool.Scan when !compact || _panel is ArchivePanel { HasQueue: false } => UiText.ReviewSubtitle,
            ModTool.Points => UiText.PointInfo,
            ModTool.Versions => UiText.VDescription,
            ModTool.Account => UiText.AccountSubtitle,
            _ => null,
        };
    }

    internal void Notify(string text, bool error = false)
    {
        Notice.Text = text;
        NoticePanel.Background = Brush.Parse(error ? "#522F3D" : "#302C48");
        NoticePanel.IsVisible = true;
        AdjustHeight();
    }

    internal void Failure(Exception ex, string message)
    {
        LogToolFailure(Log, ex, Busy);
        Notify(message, error: true);
    }

    private void Dismiss(object? sender, RoutedEventArgs e)
    {
        NoticePanel.IsVisible = false;
        AdjustHeight();
    }

    private void FinishOperation()
    {
        BusyProgress.IsIndeterminate = false;
        Busy = Operation.None;
        _cancellation = null;
        _opening = false;
        UpdateControls();
    }

    internal async Task RunAsync(Operation operation, string status, Func<CancellationToken, Task> action, bool opening = false)
    {
        if (Busy != Operation.None) return;
        using var cancel = new CancellationTokenSource();
        Busy = operation;
        _opening = opening && operation == Operation.ReadVersions;
        _cancellation = cancel;
        BusyText.Text = status;
        BusyProgress.IsIndeterminate = true;
        CancelButton.IsVisible = operation is Operation.Scan or Operation.Import or Operation.ReadVersions or Operation.Account;
        CancelButton.IsEnabled = true;
        NoticePanel.IsVisible = false;
        UpdateControls();
        try
        {
            await action(cancel.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            if (_cancellation == cancel) Notify(operation == Operation.Import ? UiText.StoppedImport : UiText.Cancelled);
        }
        catch (Exception ex) when (SupportDialog.CanReport(ex))
        {
            var message = operation switch
            {
                Operation.Import when ex is InvalidDataException => UiText.Changed,
                Operation.Import => UiText.ImportFailed,
                Operation.Scan when ex is TimeoutException => UiText.ScanTimeout,
                Operation.Scan when ex is ReviewProtocolException => UiText.ScanProtocol,
                Operation.Scan when ex is IOException or UnauthorizedAccessException && ArchiveReview.EngineAvailable => UiText.ReadFailed,
                Operation.Scan => UiText.ReviewFailed,
                Operation.Versions or Operation.ReadVersions => UiText.VLoadFail,
                _ => UiText.SessionFailed,
            };
            if (_cancellation == cancel) Failure(ex, message);
            else LogToolFailure(Log, ex, operation);
        }
        finally
        {
            if (_cancellation == cancel)
            {
                if (IsMutating && operation != Operation.Versions) RefreshProfiles(Selected?.Id);
                FinishOperation();
                Session.RequestCheck();
                if (Parent == null) Session.Release(this);
            }
        }
    }

    private void Cancel(object? sender, RoutedEventArgs e) => RequestCancellation();

    internal void RequestCancellation()
    {
        if (Busy is not (Operation.Scan or Operation.Import or Operation.ReadVersions or Operation.Account) &&
            !(Busy == Operation.Versions && Versions?.AwaitingDownload == true)) return;
        CancelButton.IsEnabled = false;
        BusyText.Text = UiText.Stopping;
        if (_opening) _busyIndicator.Update(true, defer: false);
        _cancellation?.Cancel();
    }

    internal bool DeferCloseIfBusy()
    {
        if (!IsMutating && Busy is not (Operation.ReadVersions or Operation.Account) && _panel?.CanRelease != false) return false;
        Notify(UiText.WaitBeforeClose, error: true);
        return true;
    }

    internal bool HandleShortcut(KeyEventArgs e)
    {
        if (!IsVisible) return false;
        if (Versions?.VersionShortcut(e) == true) return true;
        if (e.Key == Key.Escape)
        {
            if (ConfirmPanel.IsVisible) CloseConfirmation();
            else if (Busy != Operation.None) RequestCancellation();
            else if (NoticePanel.IsVisible) Dismiss(this, e);
            else return Versions?.GoBack() == true;
            return true;
        }
        if (!CanLeave || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || _panel is not ArchiveInputPanel input) return false;
        if (e.Key == Key.O)
        {
            input.Pick(this, new RoutedEventArgs());
            return true;
        }
        if (e.Key != Key.Enter || input is not ArchivePanel { HasQueue: true } archive) return false;
        UiOperation.Run(this, () => archive.CheckAsync());
        return true;
    }

    internal void HandleOutsidePress(PointerPressedEventArgs e)
    {
        if (!DialogOpen || new Rect(Bounds.Size).Contains(e.GetPosition(this))) return;
        if (Versions is { PreviewOpen: true } versions) versions.DismissPreview(this, e);
        else e.Handled = true;
    }

    private void SearchPendingFolder(object? sender, RoutedEventArgs e) => Versions?.SearchPendingFolder();
    private void SelectPendingArchive(object? sender, RoutedEventArgs e) => Versions?.SelectPendingArchive(sender, e);

    public Task AddArchivesAsync(IEnumerable<string?> paths) =>
        _panel is ArchiveInputPanel input ? input.AddArchivesAsync(paths) : Task.CompletedTask;

    private void DragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = _tab is ModTool.Scan or ModTool.Versions && CanLeave && e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Dropped(object? sender, DragEventArgs e) => UiOperation.Run(this, async () =>
    {
        e.Handled = true;
        if (_tab is not (ModTool.Scan or ModTool.Versions) || !CanLeave) return;
        try
        {
            if (e.DataTransfer.TryGetFiles() is { } files)
                await AddArchivesAsync(files.Select(f => f.TryGetLocalPath())).ConfigureAwait(true);
        }
        catch (Exception ex) when (SupportDialog.CanReport(ex)) { Failure(ex, UiText.ReadFailed); }
    });

    [LoggerMessage(Level = LogLevel.Warning, Message = "Mod tool action failed during {Operation}")]
    private static partial void LogToolFailure(ILogger logger, Exception error, Operation operation);
}
