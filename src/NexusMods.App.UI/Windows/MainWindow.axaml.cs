using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.ReactiveUI;
using Avalonia.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using NexusMods.App.UI.WorkspaceSystem;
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
        AddHandler(KeyDownEvent, HandleKeys, RoutingStrategies.Tunnel);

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
                .SubscribeWithErrorLogging(Workshop.Connect)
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
                .Subscribe(_ => {
                    if (WindowState == WindowState.Minimized)
                        WindowState = WindowState.Normal;

                    Activate();
                }).DisposeWith(disposables);
        });
    }

    private void OpenWorkshop(object? sender, RoutedEventArgs e)
    {
        var current = ViewModel?.WorkspaceController.ActiveWorkspace.Context as LoadoutContext;
        Workshop.Enter(current?.LoadoutId);
    }

    internal void OpenNexusAccount() => Workshop.OpenAccount();

    private void OpenVersions(object? sender, RoutedEventArgs e) => OpenVersionsFor(null);

    internal void OpenVersionsFor(NexusMods.MnemonicDB.Abstractions.EntityId? item, Workbench.VersionHint? hint = null)
    {
        var current = ViewModel?.WorkspaceController.ActiveWorkspace.Context as LoadoutContext;
        Workshop.OpenVersions(current?.LoadoutId, item, hint);
    }

    internal void ReviewLibraryUpdates(NexusMods.Sdk.Loadouts.LoadoutId profile,
        IReadOnlySet<(NexusMods.MnemonicDB.Abstractions.EntityId File, NexusMods.MnemonicDB.Abstractions.EntityId Target)>? offers,
        bool keepOld) => Workshop.ReviewLibraryUpdates(profile, offers, keepOld);

    private void HandleKeys(object? sender, KeyEventArgs e)
    {
        if (OverlayBorder.IsVisible) return;
        if (e.Key == Key.M && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && !Workshop.IsVisible)
        {
            OpenWorkshop(sender, e);
            e.Handled = true;
            return;
        }

        if (Workshop.HandleShortcut(e)) e.Handled = true;
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (Workshop.HasActiveDatabaseWork)
        {
            Workshop.WarnBeforeClosing();
            e.Cancel = true;
            return;
        }
        Workshop.RequestCancellation();
        ViewModel?.OnClose();
        base.OnClosing(e);
    }
    
    
}
