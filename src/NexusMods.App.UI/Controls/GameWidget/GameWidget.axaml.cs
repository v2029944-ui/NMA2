using System.Reactive.Disposables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.ReactiveUI;
using NexusMods.App.UI.Extensions;
using NexusMods.Sdk.Games;
using ReactiveUI;

namespace NexusMods.App.UI.Controls.GameWidget;

public partial class GameWidget : ReactiveUserControl<IGameWidgetViewModel>
{
    private readonly GameCardAction _add;
    private readonly GameCardAction _view;
    private readonly GameCardAction _remove;
    private readonly GameCardAction _forget;

    public GameWidget()
    {
        InitializeComponent();
        ImageSectionBorder.Height = ImageSizes.GameTile.Height;
        _add = new GameCardAction(AddGameButton);
        _view = new GameCardAction(ViewGameButton);
        _remove = new GameCardAction(RemoveGameButton);
        _forget = new GameCardAction(ForgetFolder);
        ClearActions();

        this.WhenActivated(d =>
            {
                this.WhenAnyValue(view => view.ViewModel!.State)
                    .Subscribe(state => ShowState(ViewModel?.Installation == null ? null : state))
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.Store)
                    .Subscribe(store =>
                        {
                            // Update the tooltip text for the game store
                            ToolTip.SetTip(StoreBackground, store);
                        }
                    )
                    .DisposeWith(d);

                this.WhenAnyValue(view => view.ViewModel!.Name)
                    .Subscribe(name =>
                        {
                            // Update the tooltip for the game name
                            ToolTip.SetTip(ImageSectionBorder, name);
                        }
                    )
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.Image, v => v.GameImage.Source)
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.Version, v => v.VersionTextBlock.Text)
                    .DisposeWith(d);

                this.OneWayBind(ViewModel, vm => vm.GameStoreIcon, v => v.GameStoreIcon.Value)
                    .DisposeWith(d);

                this.WhenAnyValue(
                        view => view.ViewModel!.Installation,
                        view => view.ViewModel!.AddGameCommand,
                        view => view.ViewModel!.ViewGameCommand,
                        view => view.ViewModel!.RemoveAllLoadoutsCommand,
                        view => view.ViewModel!.ForgetFolderCommand)
                    .Subscribe(_ => ShowInstallation())
                    .DisposeWith(d);
                Disposable.Create(ClearActions).DisposeWith(d);
            }
        );
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        ArgumentNullException.ThrowIfNull(change);
        base.OnPropertyChanged(change);
        if (change.Property != ViewModelProperty) return;

        // The first layout can run before ReactiveUI activates the control on Loaded.
        ShowInstallation();
    }

    private void ShowInstallation()
    {
        var model = ViewModel?.Installation == null ? null : ViewModel;
        ShowState(model?.State);
        ForgetFolder.IsVisible = model?.Installation?.LocatorResult.Locator is IManualGameFolders;
        GameImage.Source = model?.Image;
        GameStoreIcon.Value = model?.GameStoreIcon;
        VersionTextBlock.Text = model?.Version;
        ToolTip.SetTip(ImageSectionBorder, model?.Name);
        ToolTip.SetTip(StoreBackground, model?.Store);
        var owner = IsLoaded ? model?.Installation : null;
        _add.Show(owner, model?.AddGameCommand);
        _view.Show(owner, model?.ViewGameCommand);
        _remove.Show(owner, model?.RemoveAllLoadoutsCommand);
        _forget.Show(owner, model?.ForgetFolderCommand);
    }

    private void ShowState(GameWidgetState? state)
    {
        DetectedGameStackPanel.IsVisible = state == GameWidgetState.DetectedGame;
        AddingGameStackPanel.IsVisible = state == GameWidgetState.AddingGame;
        ManagedGameGrid.IsVisible = state == GameWidgetState.ManagedGame;
        RemovingGameStackPanel.IsVisible = state == GameWidgetState.RemovingGame;
        GameWidgetBorder.Classes.ToggleIf("Disabled", state is GameWidgetState.AddingGame or GameWidgetState.RemovingGame);
    }

    private void ClearActions()
    {
        _add.Clear();
        _view.Clear();
        _remove.Clear();
        _forget.Clear();
    }
}
