using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.ReactiveUI;
using Avalonia.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using NexusMods.App.UI.Controls.Navigation;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Pages.MyGames;
using NexusMods.App.UI.Workbench;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;
using NexusMods.App.UI.Extensions;
using ReactiveUI;

namespace NexusMods.App.UI.Windows;

public partial class MainWindow : ReactiveWindow<MainWindowViewModel>
{
    public MainWindow()
    {
        ExtendClientAreaChromeHints = ExtendClientAreaChromeHints.NoChrome;
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 44; // 44 pixels drag height to match the top bar

        InitializeComponent();
        Opened += (_, _) =>
        {
            if (ViewModel is { } model) LinkPrompt.ShowIfNeeded(model.Services);
        };
        Activated += (_, _) => ActiveTool?.Account?.UpdateLinkStatus();
        ManagerFrame.DetachedFromVisualTree += (_, _) => DisposeModTools();
        AddHandler(KeyDownEvent, HandleKeys, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, HandleOutsidePress, RoutingStrategies.Tunnel);

#if DEBUG
        this.AttachDevTools();
#endif

        this.WhenActivated(disposables =>
        {
            var storageProvider = GetTopLevel(this)?.StorageProvider;
            var clipboard = GetTopLevel(this)?.Clipboard;

            if (storageProvider is not null)
            {
                this.WhenAnyValue(view => view.ViewModel)
                    .WhereNotNull()
                    .SubscribeWithErrorLogging(vm =>
                    {
                        using var _ = vm.RegisterStorageProvider.Execute(storageProvider).Subscribe();
                    })
                    .DisposeWith(disposables);
            }

            if (clipboard is not null)
            {
                this.WhenAnyValue(view => view.ViewModel)
                    .WhereNotNull()
                    .SubscribeWithErrorLogging(vm =>
                    {
                        using var _ = vm.RegisterClipboard.Execute(clipboard).Subscribe();
                    })
                    .DisposeWith(disposables);
            }

            this.OneWayBind(ViewModel, vm => vm.TopBar, v => v.TopBarViewModelHost.ViewModel)
                .DisposeWith(disposables);

            this.OneWayBind(ViewModel, vm => vm.Spine, v => v.SpineViewModelHost.ViewModel)
                .DisposeWith(disposables);

            this.WhenAnyValue(view => view.ViewModel)
                .WhereNotNull()
                .SubscribeWithErrorLogging(_ => EnsureSession())
                .DisposeWith(disposables);
            Disposable.Create(DisposeModTools).DisposeWith(disposables);

            this.WhenAnyValue(view => view.ViewModel!.WorkspaceController.ActiveWorkspace.SelectedTab.Contents)
                .SubscribeWithErrorLogging(page => _modTools?.PageChanged(page?.ViewModel as ModToolPageViewModel))
                .DisposeWith(disposables);

            this.OneWayBind(ViewModel, vm => vm.WorkspaceController.ActiveWorkspace, view => view.WorkspaceView.ViewModel)
                .DisposeWith(disposables);

            this.WhenAnyValue(view => view.ViewModel!.LeftMenu)
                .BindTo(this, view => view.LeftMenuViewModelHost.ViewModel)
                .DisposeWith(disposables);

            this.WhenAnyValue(view => view.ViewModel!.CurrentOverlay)
                .BindTo(this, view => view.OverlayViewHost.ViewModel)
                .DisposeWith(disposables);

            this.WhenAnyValue(view => view.ViewModel!.CurrentOverlay)
                .Select(content => content != null)
                .BindTo(this, view => view.OverlayBorder.IsVisible)
                .DisposeWith(disposables);

            this.WhenAnyValue(view => view.IsActive)
                .BindTo(this, view => view.ViewModel!.IsActive)
                .DisposeWith(disposables);

            this.WhenAnyObservable(view => view.ViewModel!.BringWindowToFront)
                .OnUI()
                .Where(static shouldBringToFront => shouldBringToFront)
                .Subscribe(_ =>
                {
                    if (WindowState == WindowState.Minimized)
                        WindowState = WindowState.Normal;

                    Activate();
                }).DisposeWith(disposables);
        });
    }

    private ModToolsSession? _modTools;
    internal ModToolsSession ModTools => _modTools ??= new ModToolsSession(ViewModel!);
    private void EnsureSession() => _ = ModTools;

    private void DisposeModTools()
    {
        _modTools?.Dispose();
        _modTools = null;
    }

    // Native activation can precede workspace restoration. Window events only act on the bound workspace.
    internal ModToolsView? ActiveTool =>
        (WorkspaceView.ViewModel?.SelectedTab?.Contents.ViewModel as ModToolPageViewModel)?.Content is { Parent: not null } page ? page : null;

    private LoadoutId? ActiveProfile =>
        (WorkspaceView.ViewModel?.Context as LoadoutContext)?.LoadoutId;

    internal void OpenMyGames()
    {
        if (ViewModel?.WorkspaceController is not { } controller) return;
        var page = new PageData { FactoryId = MyGamesPageFactory.StaticId, Context = new MyGamesPageContext() };
        var home = controller.ChangeOrCreateWorkspaceByContext<HomeContext>(() => page);
        controller.OpenPage(home.Id, page, controller.GetDefaultOpenPageBehavior(page, NavigationInput.Default));
    }

    internal void OpenTool(ModTool tool, LoadoutId? profile = null, Action<ModToolsView>? request = null) =>
        ModTools.Open(tool, profile, request);

    internal void OpenVersionsFor(EntityId? item, VersionHint? hint = null) =>
        OpenTool(ModTool.Versions, ActiveProfile, page => page.OpenVersions(item, hint));

    internal void OpenAddedVersions(LoadoutId? profile, EntityId item, int count) =>
        OpenTool(ModTool.Versions, profile, page => page.ShowAddedVersions(item, count));

    private void HandleOutsidePress(object? sender, PointerPressedEventArgs e)
    {
        // A click outside a gallery must not also switch the game under it.
        if (!OverlayBorder.IsVisible && e.GetPosition(this).Y >= TopBarBorder.Bounds.Bottom)
            ActiveTool?.HandleOutsidePress(e);
    }

    private void HandleKeys(object? sender, KeyEventArgs e)
    {
        if (OverlayBorder.IsVisible || WorkspaceView.ViewModel is null) return;
        if (ActiveTool?.HandleShortcut(e) == true)
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.M && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            OpenTool(ModTool.Scan, ActiveProfile);
            e.Handled = true;
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        // The window system can acknowledge a resize on the next dispatcher turn.
        // Keep commands inside both rectangles until then. Otherwise their measured
        // positions can still lie outside the window where the next click arrives.
        if (WindowState != WindowState.Normal || SizeToContent != SizeToContent.Manual ||
            DesiredSize.Width <= 0 || DesiredSize.Height <= 0)
            return base.ArrangeOverride(finalSize);

        var content = new Size(Math.Min(finalSize.Width, DesiredSize.Width), Math.Min(finalSize.Height, DesiredSize.Height));
        base.ArrangeOverride(content);
        return finalSize;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_modTools?.DeferCloseIfBusy(Close) == true)
        {
            e.Cancel = true;
            return;
        }
        _modTools?.CancelOperations();
        ViewModel?.OnClose();
        base.OnClosing(e);
    }


}
