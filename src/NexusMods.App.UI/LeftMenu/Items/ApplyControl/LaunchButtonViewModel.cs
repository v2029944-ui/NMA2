using Avalonia.Threading;
using CliWrap.Exceptions;
using NexusMods.Sdk.Localization;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Exceptions;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Overlays;
using NexusMods.App.UI.Overlays.Generic.MessageBox.Ok;
using NexusMods.App.UI.Resources;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Sdk;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;

namespace NexusMods.App.UI.LeftMenu.Items;

public class LaunchButtonViewModel : AViewModel<ILaunchButtonViewModel>, ILaunchButtonViewModel
{
    [Reactive] public LoadoutId LoadoutId { get; set; } = Initializers.LoadoutId;

    [Reactive] public ReactiveCommand<Unit, Unit> Command { get; set; }

    public IObservable<bool> IsRunningObservable => _gameRunningTracker.GetWithCurrentStateAsStarting();

    [Reactive] public string Label { get; set; } = Language.LaunchButtonViewModel_LaunchGame_LAUNCH;

    [Reactive] public Percent? Progress { get; set; }

    private readonly ILogger<ILaunchButtonViewModel> _logger;
    private readonly IToolManager _toolManager;
    private readonly IConnection _conn;
    private readonly IJobMonitor _monitor;
    private readonly IServiceProvider _serviceProvider;
    private readonly GameRunningTracker _gameRunningTracker;

    public LaunchButtonViewModel(ILogger<ILaunchButtonViewModel> logger, IToolManager toolManager, IConnection conn, IJobMonitor monitor, IServiceProvider serviceProvider, GameRunningTracker gameRunningTracker)
    {
        _logger = logger;
        _toolManager = toolManager;
        _conn = conn;
        _monitor = monitor;
        _serviceProvider = serviceProvider;
        _gameRunningTracker = gameRunningTracker;

        this.WhenActivated(cd =>
        {
            _gameRunningTracker.GetWithCurrentStateAsStarting().ObserveOn(RxApp.MainThreadScheduler).Subscribe(isRunning =>
            {
                if (isRunning)
                    SetLabelToRunning();
                else
                    SetLabelToLaunch();
            }).DisposeWith(cd);
        });

        Command = ReactiveCommand.CreateFromTask(LaunchGame);
    }

    private async Task LaunchGame(CancellationToken token)
    {
        var marker = Sdk.Loadouts.Loadout.Load(_conn.Db, LoadoutId);
        await Dispatcher.UIThread.InvokeAsync(SetLabelToRunning);
        try
        {
            var tool = _toolManager.GetTools(marker).OfType<IRunGameTool>().First();
            await Task.Run(async () =>
            {
                if (_toolManager is IReviewedToolManager reviewed)
                    await reviewed.RunReviewedAsync(tool, marker, _monitor, PluginOrderDialog.ConfirmAsync,
                        installation => ExtenderReview.ShowAsync(_serviceProvider, installation, launching: true), token)
                        .ConfigureAwait(false);
                else
                    await _toolManager.RunTool(tool, marker, _monitor, token: token).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
        }
        catch (ExecutableInUseException)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                MessageBoxOkViewModel.ShowGameAlreadyRunningError(_serviceProvider, marker.Installation.Name));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Cancelling does not indicate a launch failure.
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                MessageBoxOkViewModel.Show(_serviceProvider, UiText.LaunchFailed, ex.Message)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error launching game");
            var code = (ex.GetBaseException() as CommandExecutionException)?.ExitCode;
            await Dispatcher.UIThread.InvokeAsync(() =>
                MessageBoxOkViewModel.Show(_serviceProvider, UiText.LaunchFailed, LaunchMessage(code)));
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(SetLabelToLaunch);
        }
    }

    internal static string LaunchMessage(int? code) => code switch
    {
        null => UiText.LaunchUnknownError,
        unchecked((int)0xC0000135) or unchecked((int)0xC0000139) or unchecked((int)0xC000007B)
            => string.Format(UiText.LaunchComponent, $"0x{code:X8}"),
        _ => string.Format(UiText.LaunchExitCode, code),
    };

    private void SetLabelToRunning() => Label = Language.LaunchButtonViewModel_LaunchGame_RUNNING;
    private void SetLabelToLaunch() => Label = Language.LaunchButtonViewModel_LaunchGame_LAUNCH;
}
