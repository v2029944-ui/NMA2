using System.Reactive.Disposables;
using System.Reactive.Linq;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Exceptions;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Controls.Navigation;
using NexusMods.App.UI.Dialog;
using NexusMods.App.UI.Dialog.Enums;
using NexusMods.UI.Sdk.Dialog;
using NexusMods.UI.Sdk.Dialog.Enums;
using NexusMods.Sdk.Localization;
using NexusMods.App.UI.Overlays;
using NexusMods.App.UI.Overlays.Generic.MessageBox.Ok;
using NexusMods.App.UI.Pages.Diff.ApplyDiff;
using NexusMods.App.UI.Resources;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Sdk;
using R3;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;
using Observable = System.Reactive.Linq.Observable;
using ReactiveCommand = ReactiveUI.ReactiveCommand;
using Unit = System.Reactive.Unit;

namespace NexusMods.App.UI.LeftMenu.Items;

public class ApplyControlViewModel : AViewModel<IApplyControlViewModel>, IApplyControlViewModel
{
    private readonly IConnection _conn;
    private readonly ISynchronizerService _syncService;
    private readonly IJobMonitor _jobMonitor;
    private readonly IWindowNotificationService _notificationService;
    private readonly IGameRegistry _gameRegistry;

    private readonly LoadoutId _loadoutId;
    private readonly IServiceProvider _serviceProvider;
    private readonly GameInstallMetadataId _gameMetadataId;
    [Reactive] private bool CanApply { get; set; } = true;
    [Reactive] public bool IsApplying { get; private set; }

    public ReactiveUI.ReactiveCommand<Unit, Unit> ApplyCommand { get; }
    public ReactiveUI.ReactiveCommand<Unit, Unit> ReviewExtenderCommand { get; }
    public ReactiveUI.ReactiveCommand<Unit, Unit> ReviewGameIndexCommand { get; }
    [Reactive] private bool CanReviewGameIndex { get; set; }
    public string? ExtenderName { get; }
    public ReactiveUI.ReactiveCommand<NavigationInformation, Unit> ShowApplyDiffCommand { get; }

    [Reactive] public bool IsProcessing { get; private set; }
    [Reactive] public string ApplyButtonText { get; private set; } = Language.ApplyControlViewModel__APPLY;

    [Reactive] public string ProcessingText { get; private set; } = "";
    [Reactive] public bool IsLaunchButtonEnabled { get; private set; } = true;

    public ILaunchButtonViewModel LaunchButtonViewModel { get; }

    public ApplyControlViewModel(LoadoutId loadoutId, IServiceProvider serviceProvider, IJobMonitor jobMonitor, IOverlayController overlayController, GameRunningTracker gameRunningTracker)
    {
        _loadoutId = loadoutId;
        _serviceProvider = serviceProvider;
        _syncService = serviceProvider.GetRequiredService<ISynchronizerService>();
        _conn = serviceProvider.GetRequiredService<IConnection>();
        _jobMonitor = jobMonitor;
        _notificationService = serviceProvider.GetRequiredService<IWindowNotificationService>();
        var windowManager = serviceProvider.GetRequiredService<IWindowManager>();
        _gameRegistry = serviceProvider.GetRequiredService<IGameRegistry>();

        var profile = Sdk.Loadouts.Loadout.Load(_conn.Db, loadoutId);
        _gameMetadataId = profile.InstallationId;
        if (ExtenderReview.Identify(profile.Game.GameId) is { } kind) ExtenderName = $"{kind} · {UiText.GameReviewExtender}";
        ReviewExtenderCommand = ReactiveCommand.CreateFromTask(ReviewExtenderAsync);
        ReviewGameIndexCommand = ReactiveCommand.CreateFromTask(ReviewIndexAsync, this.WhenAnyValue(vm => vm.CanReviewGameIndex));

        LaunchButtonViewModel = serviceProvider.GetRequiredService<ILaunchButtonViewModel>();
        LaunchButtonViewModel.LoadoutId = loadoutId;

        ApplyCommand = ReactiveCommand.CreateFromTask(Apply,
            canExecute: this.WhenAnyValue(vm => vm.CanApply));

        ShowApplyDiffCommand = ReactiveCommand.Create<NavigationInformation>(info =>
        {
            var pageData = new PageData
            {
                FactoryId = ApplyDiffPageFactory.StaticId,
                Context = new ApplyDiffPageContext
                {
                    LoadoutId = _loadoutId,
                },
            };

            var workspaceController = windowManager.ActiveWorkspaceController;

            var behavior = workspaceController.GetOpenPageBehavior(pageData, info);
            var workspaceId = workspaceController.ActiveWorkspaceId;
            workspaceController.OpenPage(workspaceId, pageData, behavior);
        });

        this.WhenActivated(disposables =>
            {
                var isProcessingObservable = _jobMonitor.HasActiveJob<ProcessLoadoutChangesJob>(job => job.LoadoutId.Equals(loadoutId))
                    .Prepend(false);

                var loadoutStatuses = Observable.Prepend(Observable.FromAsync(() => _syncService.StatusForLoadout(_loadoutId))
                        .Switch(), LoadoutSynchronizerState.Pending);

                var gameStatuses = _syncService.StatusForGame(_gameMetadataId)
                    .Prepend(GameSynchronizerState.Idle);

                var hasUnmanagingJob = _jobMonitor.HasActiveJob<UnmanageGameJob>(job =>
                {
                    if (!_gameRegistry.TryGetMetadata(job.Installation, out var metadata)) return false;
                    return metadata.GameInstallMetadataId == _gameMetadataId;
                }).Prepend(false);

                // Note(sewer):
                // Fire an initial value with StartWith because CombineLatest requires all stuff to have latest values.
                // In any case, we should prevent Apply from being available while a file is in use.
                // A file may be in use because:
                // - The user launched the game externally (e.g. through Steam).
                //     - Approximate this by seeing if any EXE in any of the game folders are running.
                //     - This is done in 'Synchronize' method.
                // - They're running a tool from within the App.
                //     - Check running jobs.
                loadoutStatuses.CombineLatest(isProcessingObservable, gameStatuses, gameRunningTracker.GetWithCurrentStateAsStarting(), hasUnmanagingJob)
                    .OnUI()
                    .Subscribe(status =>
                    {
                        var (ldStatus, isProcessing, gameStatus, running, isUnmanaging) = status;
                        IsProcessing = isProcessing;
                        CanReviewGameIndex = !isProcessing && !running && gameStatus != GameSynchronizerState.Busy && !isUnmanaging;
                        CanApply = !isProcessing
                                   && !running
                                   && gameStatus != GameSynchronizerState.Busy
                                   && ldStatus != LoadoutSynchronizerState.Pending
                                   && ldStatus != LoadoutSynchronizerState.Current
                                   && !isUnmanaging;
                        IsLaunchButtonEnabled = !isProcessing
                                                && !running
                                                && gameStatus != GameSynchronizerState.Busy
                                                && ldStatus == LoadoutSynchronizerState.Current
                                                && !isUnmanaging;

                    })
                    .DisposeWith(disposables);

                _jobMonitor.ObserveActiveJobs<SynchronizeLoadoutJob>()
                    .Prepend(ChangeSet<IJob, JobId>.Empty)
                    .QueryWhenChanged(jobs => jobs.Items
                        .Select(static job => (SynchronizeLoadoutJob)job.Definition)
                        .FirstOrDefault(job => job.LoadoutId == loadoutId))
                    .DistinctUntilChanged()
                    .Select(job => job is null
                        ? Observable.Return((Applying: false, Text: string.Empty))
                        : job.StatusMessage.AsSystemObservable()
                            .Select(static text => (Applying: true, Text: text ?? string.Empty)))
                    .Switch()
                    .OnUI()
                    .Subscribe(status =>
                    {
                        IsApplying = status.Applying;
                        ProcessingText = status.Text;
                    })
                    .DisposeWith(disposables);
            }
        );
    }

    private Task ReviewIndexAsync()
    {
        var profile = Sdk.Loadouts.Loadout.Load(_conn.Db, _loadoutId);
        if (!profile.IsValid() || !_gameRegistry.TryGetGameInstallation(profile, out var installation) ||
            installation.GetGame().Synchronizer is not ALoadoutSynchronizer sync)
        {
            _notificationService.ShowToast(UiText.GameReviewIndexMoved, ToastNotificationVariant.Failure);
            return Task.CompletedTask;
        }
        return GameIndexDialog.OpenAsync(sync, _loadoutId);
    }

    private async Task ReviewExtenderAsync()
    {
        var profile = Sdk.Loadouts.Loadout.Load(_conn.Db, _loadoutId);
        if (!profile.IsValid()) return;
        await ExtenderReview.ShowAsync(_serviceProvider, profile.InstallationInstance, launching: false).ConfigureAwait(true);
    }

    private async Task ConfirmRecoveryAsync(Sdk.Loadouts.Loadout.ReadOnly loadout, ApplyRecoveryPlan plan)
    {
        var text = plan.Committed
            ? UiMessage.Format(UiText.RecoveryFinish, plan.Files)
            : UiMessage.Format(UiText.RecoveryRollback, plan.Replacements, plan.Files);
        var dialog = DialogFactory.CreateStandardDialog(
            title: UiText.RecoveryReview,
            new StandardDialogParameters { Text = text + Environment.NewLine + Environment.NewLine + plan.Examples },
            buttonDefinitions: [DialogStandardButtons.Cancel,
                new DialogButtonDefinition(plan.Committed ? UiText.Yes : UiText.Restore,
                    ButtonDefinitionId.Accept, ButtonAction.Accept, ButtonStyling.Destructive)]);
        var result = await _serviceProvider.GetRequiredService<IWindowManager>().ShowDialog(dialog, DialogWindowType.Modal).ConfigureAwait(true);
        if (result.ButtonId != ButtonDefinitionId.Accept) return;
        await Task.Run(() => plan.ResolveAsync(loadout)).ConfigureAwait(true);
        _notificationService.ShowToast(UiText.RecoveryDone, ToastNotificationVariant.Success);
    }

    private async Task Apply()
    {
        var loadout = Sdk.Loadouts.Loadout.Load(_conn.Db, _loadoutId);
        try
        {
            if (ALoadoutSynchronizer.HasInterruptedApply(loadout.InstallationInstance))
            {
                var plan = await Task.Run(() => ApplyRecoveryPlan.InspectAsync(loadout)).ConfigureAwait(true);
                if (plan != null) await ConfirmRecoveryAsync(loadout, plan).ConfigureAwait(true);
                return;
            }
            if (_syncService is IReviewedOrderService reviewed)
            {
                var applied = await Task.Run(() => reviewed.SynchronizeReviewedAsync(_loadoutId, PluginOrderDialog.ConfirmAsync))
                    .ConfigureAwait(true);
                if (!applied) return;
            }
            else
            {
                await Task.Run(() => _syncService.Synchronize(_loadoutId)).ConfigureAwait(true);
            }

            _notificationService.ShowToast(Language.ToastNotification_Applied__0__successfully, ToastNotificationVariant.Success);
        }
        catch (ExecutableInUseException)
        {
            await MessageBoxOkViewModel.ShowGameAlreadyRunningError(_serviceProvider, loadout.Installation.Name);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _notificationService.ShowToast(error.Message, ToastNotificationVariant.Failure);
        }
    }
}
