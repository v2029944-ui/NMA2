using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia.ReactiveUI;
using ReactiveUI;

namespace NexusMods.App.UI.Pages.MyGames;

public partial class MyGamesView : ReactiveUserControl<IMyGamesViewModel>
{
    public MyGamesView()
    {
        InitializeComponent();

        this.WhenActivated(d =>
            {
                this.WhenAnyValue(view => view.ViewModel!.InstalledGames)
                    .BindToView(this, view => view.DetectedGamesItemsControl.ItemsSource)
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.SupportedGames)
                    .BindToView(this, view => view.SupportedGamesItemsControl.ItemsSource)
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.SupportedGames.Count)
                    .Subscribe(count => AllCurrentlySupportedGames.IsVisible = count > 0)
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.DetectionStatus)
                    .Select(status => !string.IsNullOrEmpty(status))
                    .BindToView(this, view => view.DetectionNotice.IsVisible)
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.IsDetecting, view => view.ViewModel!.InstalledGames.Count)
                    .Subscribe(state =>
                    {
                        var (detecting, count) = state;
                        DiscoveryProgress.IsVisible = detecting;
                        DetectedGamesEmptyState.IsVisible = !detecting;
                        DetectedGamesEmptyState.IsActive = !detecting && count == 0;
                    })
                    .DisposeWith(d);
            }
        );
    }
}
