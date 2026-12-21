using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia.ReactiveUI;
using ReactiveUI;

namespace NexusMods.App.UI.Pages.MyLoadouts;

public partial class MyLoadoutsView : ReactiveUserControl<IMyLoadoutsViewModel>
{
    public MyLoadoutsView()
    {
        InitializeComponent();

        this.WhenActivated(d =>
        {
            this.OneWayBind(ViewModel, vm => vm.GameSectionViewModels, v => v.GameSectionsItemsControl.ItemsSource)
                .DisposeWith(d);

            this.WhenAnyValue(v => v.ViewModel!.HasSnapshot, v => v.ViewModel!.GameSectionViewModels.Count)
                .Select(state => state.Item1 && state.Item2 == 0)
                .BindToView(this, view => view.MyLoadoutsEmptyState.IsActive)
                .DisposeWith(d);
        });
    }
}

