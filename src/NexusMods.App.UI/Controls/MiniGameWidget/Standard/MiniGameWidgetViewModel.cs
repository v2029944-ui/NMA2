using System.Reactive.Disposables;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Helpers;
using NexusMods.Sdk.Games;
using NexusMods.UI.Sdk;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;

namespace NexusMods.App.UI.Controls.MiniGameWidget.Standard;

public class MiniGameWidgetViewModel : AViewModel<IMiniGameWidgetViewModel>, IMiniGameWidgetViewModel
{
    public MiniGameWidgetViewModel(ILogger<MiniGameWidgetViewModel> logger)
    {
        LocateFolderCommand = Initializers.DisabledReactiveCommand;

        this.WhenActivated(disposables =>
        {
            ImageHelper.ObserveCardImage(this.WhenAnyValue(vm => vm.Game), tile: false, logger)
                .Subscribe(_ => this.RaisePropertyChanged(nameof(Image)))
                .DisposeWith(disposables);
        });
    }

    private IGame? _game;

    public IGame? Game
    {
        get => _game;
        set
        {
            if (ReferenceEquals(_game, value)) return;
            Name = value?.DisplayName ?? "";
            this.RaiseAndSetIfChanged(ref _game, value);
        }
    }

    public GameInstallation[]? GameInstallations { get; set; }
    [Reactive] public string Name { get; set; } = "";
    public bool IsFound { get; set; }
    public Bitmap Image => ImageHelper.CachedCardImage(Game, tile: false)!;
    [Reactive] public ReactiveUI.ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> LocateFolderCommand { get; set; }

}
