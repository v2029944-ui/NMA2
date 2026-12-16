using System.Reactive;
using System.Reactive.Disposables;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.ReactiveUI;
using ReactiveUI;

namespace NexusMods.App.UI.Controls.MiniGameWidget.Standard;

public partial class MiniGameWidget : ReactiveUserControl<IMiniGameWidgetViewModel>
{
    public MiniGameWidget()
    {
        InitializeComponent();
        ToolTip.AddToolTipOpeningHandler(NameTextBlock, (_, e) =>
        {
            // Text layout is available after arrange. Avoid forcing it for every game at startup.
            e.Cancel = NameTextBlock.TextTrimming == TextTrimming.None ||
                       !NameTextBlock.TextLayout.TextLines.Any(line => line.HasCollapsed);
        });

        this.WhenActivated(d =>
            {
                this.OneWayBind(ViewModel, vm => vm.Image, v => v.GameImage.Source)
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.Name)
                    .Subscribe(name =>
                        {
                            NameTextBlock.Text = name;
                            ToolTip.SetTip(NameTextBlock, name);
                        }
                    )
                    .DisposeWith(d);
                
                this.BindCommand<MiniGameWidget, IMiniGameWidgetViewModel, ReactiveCommand<Unit, Unit>, StandardButton>(ViewModel, vm => vm.LocateFolderCommand, view => view.ButtonGameNotFound)
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.Game)
                    .Subscribe(game =>
                    {
                        GogGrid.IsVisible = !(game?.StoreIdentifiers.GOGProductIds.IsEmpty ?? false);
                        SteamGrid.IsVisible = !(game?.StoreIdentifiers.SteamAppIds.IsEmpty ?? false);
                        EpicGrid.IsVisible = !(game?.StoreIdentifiers.EGSCatalogItemId.IsEmpty ?? false);
                    })
                    .DisposeWith(d);
            }
        );
    }
}
