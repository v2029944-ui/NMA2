using System.Reactive.Disposables;
using Avalonia.ReactiveUI;
using NexusMods.App.UI.Controls;
using ReactiveUI;

namespace NexusMods.App.UI.Pages.Diff.ApplyDiff;

public partial class ApplyDiffView : ReactiveUserControl<IApplyDiffViewModel>
{
    public ApplyDiffView()
    {
        InitializeComponent();
        var progress = new ReadIndicator(ReadingFiles);

        this.WhenActivated(d =>
            {
                this.OneWayBind(ViewModel, vm => vm.BodyViewModel, v => v.TreeViewHost.ViewModel)
                    .DisposeWith(d);

                this.WhenAnyObservable(view => view.ViewModel!.RefreshCommand.IsExecuting)
                    .Subscribe(executing => progress.Update(executing))
                    .DisposeWith(d);

                this.BindCommand(ViewModel, vm => vm.RefreshCommand, v => v.RefreshButton)
                    .DisposeWith(d);
            }
        );
    }
}

