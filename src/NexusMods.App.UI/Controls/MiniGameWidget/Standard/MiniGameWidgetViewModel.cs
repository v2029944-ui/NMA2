using System.Reactive.Disposables;
using System.Reactive.Linq;
using Avalonia.Media.Imaging;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Games;
using NexusMods.App.UI.Helpers;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.UI.Sdk;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;

namespace NexusMods.App.UI.Controls.MiniGameWidget.Standard;

public class MiniGameWidgetViewModel : AViewModel<IMiniGameWidgetViewModel>, IMiniGameWidgetViewModel
{
    public MiniGameWidgetViewModel(ILogger<MiniGameWidgetViewModel> logger)
    {
        _image = this
            .WhenAnyValue(vm => vm.Game)
            .WhereNotNull()
            .DistinctUntilChanged()
            .Select(game => Observable.FromAsync(() => ImageHelper.LoadGameIconAsync(game, (int)ImageSizes.GameThumbnail.Width, logger).AsTask()))
            .Switch()
            .WhereNotNull()
            .ToProperty(this, vm => vm.Image, scheduler: RxApp.MainThreadScheduler);

        LocateFolderCommand = Initializers.DisabledReactiveCommand;

        this.WhenActivated(disposables => { _image.DisposeWith(disposables); });
    }

    [Reactive] public IGame? Game { get; set; }
    public GameInstallation[]? GameInstallations { get; set; }
    [Reactive] public string Name { get; set; } = "";
    public bool IsFound { get; set; }
    public Bitmap Image => _image.Value;
    public ReactiveUI.ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> LocateFolderCommand { get; set; }

    private readonly ObservableAsPropertyHelper<Bitmap> _image;
}
