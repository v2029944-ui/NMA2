using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia;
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
            var current = new SerialDisposable().DisposeWith(d);
            this.GetObservable(DataContextProperty)
                .Select(context => context as IMyGamesViewModel)
                .Subscribe(model =>
                {
                    var bindings = new CompositeDisposable();
                    current.Disposable = bindings;
                    // A nested property subscription doesn't emit when its parent becomes null.
                    DetectedGamesItemsControl.ItemsSource = model?.InstalledGames;
                    SupportedGamesItemsControl.ItemsSource = model?.SupportedGames;
                    if (model is null)
                    {
                        PreviewGamesControl.ItemsSource = null;
                        PreviewGamesControl.IsVisible = false;
                        AllCurrentlySupportedGames.IsVisible = false;
                        DetectionNotice.IsVisible = false;
                        DetectedGamesEmptyState.IsVisible = false;
                        DetectedGamesEmptyState.IsActive = false;
                        discovery.Update(false);
                        return;
                    }

                    model.WhenAnyValue(vm => vm.IsDetecting)
                        .Subscribe(detecting =>
                        {
                            var showPreview = !detecting && model.PreviewGames.Count > 0;
                            PreviewGamesControl.ItemsSource = showPreview ? model.PreviewGames : null;
                            PreviewGamesControl.IsVisible = showPreview;
                            discovery.Update(detecting);
                        })
                        .DisposeWith(bindings);

                    model.WhenAnyValue(vm => vm.SupportedGames.Count, vm => vm.IsDetecting)
                        .Subscribe(state => AllCurrentlySupportedGames.IsVisible = state.Item1 > 0 && !state.Item2)
                        .DisposeWith(bindings);

                    model.WhenAnyValue(vm => vm.IsDetecting, vm => vm.InstalledGames.Count, vm => vm.DetectionStatus)
                        .Subscribe(state =>
                        {
                            var (detecting, count, status) = state;
                            var hasStatus = !string.IsNullOrEmpty(status);
                            DetectionNotice.IsVisible = hasStatus;
                            DetectedGamesEmptyState.IsVisible = !detecting && (count != 0 || hasStatus);
                            DetectedGamesEmptyState.IsActive = !detecting && count == 0;
                        })
                        .DisposeWith(bindings);
                })
                .DisposeWith(d);
        });
    }
}
