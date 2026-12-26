using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.ReactiveUI;
using NexusMods.Abstractions.Games;
using NexusMods.Sdk.Localization;
using ReactiveUI;

namespace NexusMods.App.UI.Controls.MiniGameWidget.Standard;

public partial class MiniGameWidget : ReactiveUserControl<IMiniGameWidgetViewModel>
{
    private readonly GameCardAction _locate;

    public MiniGameWidget()
    {
        InitializeComponent();
        _locate = new GameCardAction(ButtonGameNotFound);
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
                    .Subscribe(ShowName)
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.Game, view => view.ViewModel!.LocateFolderCommand)
                    .Subscribe(_ => ShowGame(ViewModel?.Game))
                    .DisposeWith(d);
                Disposable.Create(_locate.Clear).DisposeWith(d);
            }
        );
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property != ViewModelProperty) return;

        // Names and available stores determine the first layout, before Loaded.
        ShowGame(ViewModel?.Game);
    }

    private void ShowName(string? name)
    {
        if (ViewModel?.Game == null) name = null;
        NameTextBlock.Text = name;
        AutomationProperties.SetName(ButtonGameNotFound,
            string.IsNullOrEmpty(name) ? UiText.LocateGameFolder : $"{UiText.LocateGameFolder} · {name}");
        ToolTip.SetTip(NameTextBlock, name);
    }

    private void ShowGame(IGame? game)
    {
        ShowName(ViewModel?.Name);
        GameImage.Source = game == null ? null : ViewModel?.Image;
        GogGrid.IsVisible = game?.StoreIdentifiers.GOGProductIds.IsEmpty == false;
        SteamGrid.IsVisible = game?.StoreIdentifiers.SteamAppIds.IsEmpty == false;
        EpicGrid.IsVisible = game?.StoreIdentifiers.EGSCatalogItemId.IsEmpty == false;
        _locate.Show(IsLoaded ? game : null, ViewModel?.LocateFolderCommand);
    }
}
