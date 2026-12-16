using System.Reactive;
using Microsoft.Extensions.Logging;
using NexusMods.Sdk.Localization;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.App.UI.Controls.Trees;
using NexusMods.App.UI.Resources;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.UI.Sdk.Icons;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Sdk;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;

namespace NexusMods.App.UI.Pages.Diff.ApplyDiff;

public class ApplyDiffViewModel : APageViewModel<IApplyDiffViewModel>, IApplyDiffViewModel
{
    private readonly IServiceProvider _serviceProvider;
    private DiffTreeViewModel? _fileTreeViewModel;

    [Reactive] public IViewModelInterface BodyViewModel { get; set; } = null!;

    public ReactiveCommand<Unit, Unit> RefreshCommand { get; }

    public ApplyDiffViewModel(IWindowManager windowManager, IServiceProvider serviceProvider) : base(windowManager)
    {
        TabTitle = Language.ApplyDiffViewModel_PageTitle;
        TabIcon = IconValues.ListFilled;

        _serviceProvider = serviceProvider;

        RefreshCommand = ReactiveCommand.CreateFromTask(RefreshAsync);
    }

    public void Initialize(LoadoutId loadoutId)
    {
        _fileTreeViewModel = new DiffTreeViewModel(loadoutId,
            _serviceProvider.GetRequiredService<ISynchronizerService>(),
            _serviceProvider.GetRequiredService<IConnection>()
        );
        BodyViewModel = _fileTreeViewModel;
        RefreshCommand.Execute().Subscribe();
    }

    private async Task RefreshAsync()
    {
        if (_fileTreeViewModel is not { } tree) return;
        try
        {
            await Task.Run(tree.RefreshAsync);
        }
        catch (Exception ex)
        {
            _serviceProvider.GetRequiredService<ILogger<ApplyDiffViewModel>>().LogWarning(ex, "Unable to preview changes");
            _serviceProvider.GetRequiredService<IWindowNotificationService>()
                .ShowToast(string.Format(UiText.CannotPreviewChanges, ex.Message));
        }
    }
}
