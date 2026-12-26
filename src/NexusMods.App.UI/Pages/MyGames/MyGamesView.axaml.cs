using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia.ReactiveUI;
using NexusMods.App.UI.Controls;
using ReactiveUI;

namespace NexusMods.App.UI.Pages.MyGames;

public partial class MyGamesView : ReactiveUserControl<IMyGamesViewModel>
{
    public MyGamesView()
    {
        InitializeComponent();
        var discovery = new ReadIndicator(DiscoveryProgress);

        this.WhenActivated(d =>
            {
                this.WhenAnyValue(view => view.ViewModel)
                    .Subscribe(model =>
                    {
                        PreviewGamesControl.ItemsSource = model?.PreviewGames;
                        PreviewGamesControl.IsVisible = model?.PreviewGames.Count > 0;
                    })
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.InstalledGames)
                        .BindToView(this, view => view.DetectedGamesItemsControl.ItemsSource)
                        .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.SupportedGames)
                    .BindToView(this, view => view.SupportedGamesItemsControl.ItemsSource)
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.SupportedGames.Count, view => view.ViewModel!.IsDetecting)
                    .Subscribe(state => AllCurrentlySupportedGames.IsVisible = state.Item1 > 0 && !state.Item2)
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.DetectionStatus)
                    .Select(status => !string.IsNullOrEmpty(status))
                    .BindToView(this, view => view.DetectionNotice.IsVisible)
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.IsDetecting, view => view.ViewModel!.InstalledGames.Count,
                        view => view.ViewModel!.DetectionStatus)
                    .Subscribe(state =>
                    {
                        var (detecting, count, status) = state;
                        discovery.Update(detecting);
                        var hasStatus = !string.IsNullOrEmpty(status);
                        DetectedGamesEmptyState.IsVisible = !detecting && (count != 0 || hasStatus);
                        DetectedGamesEmptyState.IsActive = !detecting && count == 0;
                    })
                    .DisposeWith(d);
            }
        );
    }
}
