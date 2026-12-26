using NexusMods.Sdk.Localization;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.App.UI.Helpers;
using NexusMods.App.UI.Resources;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Settings;
using NexusMods.UI.Sdk;
using NexusMods.UI.Sdk.Icons;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;

namespace NexusMods.App.UI.Controls.GameWidget;

public class GameWidgetViewModel : AViewModel<IGameWidgetViewModel>, IGameWidgetViewModel
{
    public GameWidgetViewModel(ILogger<GameWidgetViewModel> logger, ISettingsManager settingsManager, IFileHashesService fileHashesService)
    {
        AddGameCommand = ReactiveCommand.Create(() => { });
        ViewGameCommand = ReactiveCommand.Create(() => { });
        RemoveAllLoadoutsCommand = ReactiveCommand.Create(() => { });

        this.WhenActivated(disposables =>
            {
                ShowDetails(Installation);

                this.WhenAnyValue(vm => vm.Installation)
                    .Select(installation => installation == null
                        ? Observable.Return("")
                        : Observable.FromAsync(async cancellationToken =>
                        {
                            await fileHashesService.GetFileHashesDb().AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
                            var locatorIds = installation.LocatorResult.LocatorIds.ToArray();
                            if (!fileHashesService.TryGetVanityVersion((installation.LocatorResult.Store, locatorIds), out var vanityVersion))
                                return Language.GameWidget_VersionUnknown;
                            return UiMessage.Format(UiText.VersionOf, vanityVersion.Value);
                        }).ObserveOn(RxApp.MainThreadScheduler))
                    .Switch()
                    .BindToVM(this, vm => vm.Version)
                    .DisposeWith(disposables);

                IsManagedObservable
                    .Select(v => v ? GameWidgetState.ManagedGame : GameWidgetState.DetectedGame)
                    .OnUI()
                    .BindToVM(this, vm => vm.State)
                    .DisposeWith(disposables);

                var games = this.WhenAnyValue(vm => vm.Installation).Select(installation => installation?.Game);
                ImageHelper.ObserveCardImage(games, tile: true, logger)
                    .Subscribe(_ => this.RaisePropertyChanged(nameof(Image)))
                    .DisposeWith(disposables);
            }
        );
    }

    /// <summary>
    /// Returns an <see cref="IconValue"/> for a given <see cref="GameStore"/>.
    /// </summary>
    /// <param name="store">A <see cref="GameStore"/> object</param>
    /// <returns>An <see cref="IconValue"/> icon representing the game store or a question mark icon if not found.</returns>
    internal static IconValue MapGameStoreToIcon(GameStore store)
    {
        if (store == GameStore.Steam)
            return IconValues.Steam;
        else if (store == GameStore.GOG)
            return IconValues.GOG;
        else if (store == GameStore.EGS)
            return IconValues.Epic;
        else if (store == GameStore.Origin)
            return IconValues.Ubisoft;
        else if (store == GameStore.EADesktop)
            return IconValues.EA;
        else if (store == GameStore.XboxGamePass)
            return IconValues.Xbox;

        if (store == GameStore.ManuallyAdded) return IconValues.Folder;
        return IconValues.Help;
    }

    private void ShowDetails(GameInstallation? installation)
    {
        var location = installation?.LocatorResult;
        Name = installation?.Game.DisplayName ?? "";
        Store = location?.Store == GameStore.ManuallyAdded
            ? $"{UiText.ManualSource} · {location.Path}"
            : location?.Store.Value ?? "";
        GameStoreIcon = location == null ? new IconValue() : MapGameStoreToIcon(location.Store);
    }

    private GameInstallation? _installation;

    public GameInstallation? Installation
    {
        get => _installation;
        set
        {
            if (value == _installation) return;
            // The view reads the label before activation, including when a card is recycled.
            Version = "";
            ShowDetails(value);
            this.RaiseAndSetIfChanged(ref _installation, value);
        }
    }

    [Reactive] public string Name { get; set; } = "";
    [Reactive] public string Version { get; set; } = "";
    [Reactive] public string Store { get; set; } = "";
    [Reactive] public IconValue GameStoreIcon { get; set; } = new IconValue();

    public Bitmap Image => ImageHelper.CachedCardImage(Installation?.Game, tile: true)!;

    [Reactive] public ReactiveCommand<Unit, Unit> AddGameCommand { get; set; }

    [Reactive] public ReactiveCommand<Unit, Unit> ViewGameCommand { get; set; }

    [Reactive] public ReactiveCommand<Unit, Unit> RemoveAllLoadoutsCommand { get; set; }
    [Reactive] public ReactiveCommand<Unit, Unit> ForgetFolderCommand { get; set; } = Initializers.DisabledReactiveCommand;

    public IObservable<bool> IsManagedObservable { get; set; } = Observable.Return(false);


    [Reactive] public GameWidgetState State { get; set; }
}
