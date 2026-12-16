using System.Reactive.Disposables;
using Avalonia.ReactiveUI;
using JetBrains.Annotations;
using ReactiveUI;

namespace NexusMods.App.UI.LeftMenu.Home;

[UsedImplicitly]
public partial class HomeLeftMenuView : ReactiveUserControl<IHomeLeftMenuViewModel>
{
    public HomeLeftMenuView()
    {
        InitializeComponent();

        this.WhenActivated(d =>
        {
            this.OneWayBind(ViewModel, vm => vm.VersionsItem, view => view.VersionsItem.ViewModel)
                .DisposeWith(d);

            this.OneWayBind(ViewModel, vm => vm.ScanItem, view => view.ScanItem.ViewModel)
                .DisposeWith(d);

            this.OneWayBind(ViewModel, vm => vm.PointsItem, view => view.PointsItem.ViewModel)
                .DisposeWith(d);

            this.OneWayBind(ViewModel, vm => vm.ImportItem, view => view.ImportItem.ViewModel)
                .DisposeWith(d);

            this.OneWayBind(ViewModel, vm => vm.LeftMenuItemMyGames, view => view.MyGamesItem.ViewModel)
                .DisposeWith(d);
            
            this.OneWayBind(ViewModel, vm => vm.LeftMenuItemMyLoadouts, view => view.MyLoadoutsItem.ViewModel)
                .DisposeWith(d);
        });
    }
}
