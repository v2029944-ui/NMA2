using NexusMods.Sdk.Localization;
using NexusMods.App.UI.Overlays.Generic.MessageBox.Ok;
using System.Collections.ObjectModel;
using System.Reactive.Disposables;
using Avalonia.Threading;
using DynamicData;
using DynamicData.Binding;
using DynamicData.Kernel;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Controls.GameWidget;
using NexusMods.App.UI.Resources;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.UI.Sdk.Icons;
using NexusMods.MnemonicDB.Abstractions;
using OneOf;
using OneOf.Types;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;
using System.Reactive;
using System.Reactive.Linq;
using DynamicData.Aggregation;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.App.UI.Controls.MarkdownRenderer;
using NexusMods.App.UI.Controls.MiniGameWidget.Standard;
using NexusMods.App.UI.Dialog;
using NexusMods.App.UI.Dialog.Enums;
using NexusMods.App.UI.Extensions;
using NexusMods.App.UI.Overlays;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Sdk;
using NexusMods.UI.Sdk.Dialog;
using NexusMods.UI.Sdk.Dialog.Enums;
using GameInstallMetadata = NexusMods.Sdk.Games.GameInstallMetadata;

namespace NexusMods.App.UI.Pages.MyGames;

[UsedImplicitly]
public class MyGamesViewModel : APageViewModel<IMyGamesViewModel>, IMyGamesViewModel
{

    private readonly ILibraryService _libraryService;
    private readonly CollectionDownloader _collectionDownloader;
    private readonly IWindowManager _windowManager;
    private readonly IOverlayController _overlayController;
    private readonly IConnection _connection;
    private readonly IServiceProvider _serviceProvider;
    private readonly ISynchronizerService _syncService;
    private readonly ILoadoutManager _loadoutManager;
    private readonly IGameRegistry _gameRegistry;

    private ReadOnlyObservableCollection<IViewModelInterface> _supportedGames = new([]);
    private ReadOnlyObservableCollection<IGameWidgetViewModel> _installedGames = new([]);

    [Reactive] public bool IsDetecting { get; private set; } = true;
    [Reactive] public string DetectionStatus { get; private set; } = UiText.GamesSearching;
    public ReadOnlyObservableCollection<IGameWidgetViewModel> InstalledGames => _installedGames;
    public ReadOnlyObservableCollection<IViewModelInterface> SupportedGames => _supportedGames;

    public IReadOnlyList<GamePreviewSession> PreviewGames { get; }

    public MyGamesViewModel(
        IWindowManager windowManager,
        IServiceProvider serviceProvider,
        IConnection conn,
        ILogger<MyGamesViewModel> logger,
        IOverlayController overlayController,
        ISynchronizerService syncService,
        IGameRegistry gameRegistry) : base(windowManager)
    {
        var libraryDataProviders = serviceProvider.GetServices<ILibraryDataProvider>().ToArray();

        PreviewGames = serviceProvider.GetServices<GamePreviewSession>().ToArray();
        _collectionDownloader = serviceProvider.GetRequiredService<CollectionDownloader>();
        _libraryService = serviceProvider.GetRequiredService<ILibraryService>();
        var jobMonitor = serviceProvider.GetRequiredService<IJobMonitor>();
        _overlayController = overlayController;
        _connection = conn;
        _loadoutManager = serviceProvider.GetRequiredService<ILoadoutManager>();
        _gameRegistry = gameRegistry;

        TabTitle = Language.MyGames;
        TabIcon = IconValues.GamepadOutline;

        _serviceProvider = serviceProvider;
        _syncService = syncService;
        _windowManager = windowManager;

        var folders = serviceProvider.GetRequiredService<IManualGameFolders>();
        var picker = serviceProvider.GetRequiredService<IAvaloniaInterop>();
        var notifications = serviceProvider.GetRequiredService<IWindowNotificationService>();
        this.WhenActivated(d =>
            {
                // The bound Jobs collection can change on a worker thread. Read snapshots
                // of the two relevant job types while this page is active.
                var jobs = jobMonitor.GetObservableChangeSet<IJobDefinition>()
                    .Filter(static job => job.Definition is CreateLoadoutJob or UnmanageGameJob)
                    .AsObservableCache(applyLocking: true)
                    .DisposeWith(d);
                var detected = new SourceList<GameInstallation>().DisposeWith(d);
                HashSet<GameInstallation> unavailable = [];
                var available = new ObservableCollectionExtended<IViewModelInterface>();
                _supportedGames = new ReadOnlyObservableCollection<IViewModelInterface>(available);
                var previewWatch = new CompositeDisposable().DisposeWith(d);
                (int Installed, bool HasErrors, int Unavailable) lastDiscovery = default;
                var hasDiscovery = false;

                detected.Connect()
                    .Transform(installation =>
                        {
                            var vm = _serviceProvider.GetRequiredService<IGameWidgetViewModel>();
                            vm.Installation = installation;

                            vm.ForgetFolderCommand = ReactiveCommand.CreateFromTask(() =>
                                ChangeFolder(async () => await folders.ForgetAsync(installation)));
                            vm.AddGameCommand = ReactiveCommand.CreateFromTask(async () =>
                            {
                                if (GetJobRunningForGameInstallation(installation, jobs).IsT1) return;
                                try { await AddGameHandler(installation, vm); }
                                catch (Exception ex)
                                {
                                    logger.LogError(ex, "Could not manage {Game}", installation.Game.DisplayName);
                                    vm.State = GetLoadout(conn, installation).HasValue ? GameWidgetState.ManagedGame : GameWidgetState.DetectedGame;
                                    await MessageBoxOkViewModel.Show(serviceProvider, installation.Game.DisplayName, UiText.GameAddFailed);
                                }
                            }, canExecute: Observable.Return(!unavailable.Contains(installation)));

                            vm.RemoveAllLoadoutsCommand = ReactiveCommand.CreateFromTask(async () =>
                            {
                                if (GetJobRunningForGameInstallation(installation, jobs).IsT2) return;

                                var filesToDelete = libraryDataProviders.SelectMany(dataProvider => dataProvider.GetAllFiles(installation.Game.GameId)).ToArray();
                                var totalSize = filesToDelete.Sum(static Size (file) => file.Size);

                                var collections = CollectionDownloader.GetCollections(conn.Db, installation.Game.NexusModsGameId.Value);

                                var overlay = new RemoveGameOverlayViewModel
                                {
                                    GameName = installation.Game.DisplayName,
                                    NumDownloads = filesToDelete.Length,
                                    SumDownloadsSize = totalSize,
                                    NumCollections = collections.Length,
                                };

                                var result = await overlayController.EnqueueAndWait(overlay);
                                if (!result.ShouldRemoveGame) return;

                                vm.State = GameWidgetState.RemovingGame;
                                try
                                {
                                    await Task.Run(() => RemoveGame(installation, result.ShouldDeleteDownloads, filesToDelete, collections)).ConfigureAwait(true);
                                    vm.State = GameWidgetState.DetectedGame;
                                }
                                catch (InvalidOperationException) when (result.ShouldDeleteDownloads && !CanDeleteDownloads(conn.Db, filesToDelete))
                                {
                                    vm.State = GetLoadout(conn, installation).HasValue ? GameWidgetState.ManagedGame : GameWidgetState.DetectedGame;
                                    notifications.ShowToast(UiText.ReadOnly, ToastNotificationVariant.Failure);
                                }
                            });

                            vm.ViewGameCommand = ReactiveCommand.Create(() =>
                            {
                                NavigateToLoadoutLibrary(conn, installation);
                            });

                            vm.IsManagedObservable = Loadout.ObserveAll(conn)
                                .Filter(l => l.IsVisibleProfile() && _gameRegistry.TryGetGameInstallation(l, out var match) &&
                                             match.Game.GameId == installation.Game.GameId &&
                                             match.LocatorResult.Store == installation.LocatorResult.Store &&
                                             match.LocatorResult.Path == installation.LocatorResult.Path)
                                .Count()
                                .Select(c => c > 0)
                                .DistinctUntilChanged();

                            var job = GetJobRunningForGameInstallation(installation, jobs);

                            // fixes when the page loads and a job is still running
                            vm.State = job.Value switch
                            {
                                CreateLoadoutJob _ => GameWidgetState.AddingGame,
                                UnmanageGameJob _ => GameWidgetState.RemovingGame,
                                _ => GameWidgetState.DetectedGame,
                            };

                            return vm;
                        }
                    )
                    .OnUI()
                    .Bind(out _installedGames)
                    .SubscribeWithErrorLogging()
                    .DisposeWith(d);

                (GameDiscoveryResult Result, HashSet<GameInstallation> Missing) Discover()
                {
                    var result = gameRegistry is IGameDiscovery discovery
                        ? discovery.DiscoverGames()
                        : new GameDiscoveryResult(gameRegistry.LocateGameInstallations(), HasErrors: false);
                    var missing = result.Installations.Where(static game => !IsAvailable(game)).ToHashSet();
                    return (result, missing);
                }

                // Discover is synchronous and can block for a long time. Keeping it off the shared pool starts the
                // scan together with the operation and leaves the pool free for timers and UI continuations.
                Task<(GameDiscoveryResult Result, HashSet<GameInstallation> Missing)> DiscoverAsync(CancellationToken token) =>
                    Task.Factory.StartNew(Discover, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                string StatusFor(int installed, bool hasErrors, int unavailableCount)
                {
                    return (installed, hasErrors, unavailableCount) switch
                    {
                        (0, true, _) => UiText.GameSearchFailed,
                        (0, false, _) when PreviewGames.Count == 0 => UiText.GamesMissing,
                        (0, false, _) when PreviewGames.All(static preview => preview.State.Result is { Candidates.IsEmpty: true }) => UiText.GamesMissing,
                        (0, false, _) => string.Empty,
                        (_, _, > 0) => UiText.ManualGameUnavailable,
                        (_, true, _) => UiText.GameSearchPartial,
                        _ => string.Empty,
                    };
                }

                void RefreshFromPreviews()
                {
                    if (d.IsDisposed || !hasDiscovery) return;
                    if (lastDiscovery.Installed != 0 || lastDiscovery.HasErrors || lastDiscovery.Unavailable != 0) return;
                    if (PreviewGames.Count == 0) return;
                    DetectionStatus = StatusFor(lastDiscovery.Installed, lastDiscovery.HasErrors, lastDiscovery.Unavailable);
                }

                void PreviewChanged()
                {
                    if (d.IsDisposed) return;
                    if (Dispatcher.UIThread.CheckAccess()) RefreshFromPreviews();
                    else Dispatcher.UIThread.Post(RefreshFromPreviews);
                }

                void WatchPreviews()
                {
                    // Replacing the last observer would cancel a scan still needed by this view.
                    var needed = lastDiscovery.Installed == 0 && !lastDiscovery.HasErrors &&
                                 lastDiscovery.Unavailable == 0 && PreviewGames.Count > 0;
                    if (!needed)
                    {
                        previewWatch.Clear();
                        return;
                    }

                    if (previewWatch.Count > 0) return;

                    foreach (var preview in PreviewGames)
                    {
                        preview.Observe(PreviewChanged).DisposeWith(previewWatch);
                    }
                }

                void Populate((GameDiscoveryResult Result, HashSet<GameInstallation> Missing) snapshot)
                {
                    var games = snapshot.Result.Installations;
                    unavailable = snapshot.Missing;
                    lastDiscovery = (games.Length, snapshot.Result.HasErrors, unavailable.Count);
                    hasDiscovery = true;
                    // Observe before reading the previews: a read that settles in between is posted to the UI and
                    // selects the same final status as reading its snapshot here.
                    WatchPreviews();
                    DetectionStatus = StatusFor(lastDiscovery.Installed, lastDiscovery.HasErrors, lastDiscovery.Unavailable);
                    detected.Edit(items =>
                    {
                        items.Clear();
                        items.AddRange(games);
                    });
                    using var batch = available.SuspendNotifications();
                    available.Clear();
                    foreach (var game in serviceProvider.GetServices<IGameData>().OfType<IGame>()
                                 .DistinctBy(g => g.GameId).OrderBy(g => g.DisplayName))
                    {
                        if (games.Any(i => i.Game.GameId == game.GameId)) continue;
                        var vm = serviceProvider.GetRequiredService<IMiniGameWidgetViewModel>();
                        vm.Game = game;
                        vm.Name = game.DisplayName;
                        vm.GameInstallations = [];
                        vm.LocateFolderCommand = ReactiveCommand.CreateFromTask(async () =>
                        {
                            await ChangeFolder(async () =>
                            {
                                var selected = await picker.PickFolderAsync(string.Format(UiText.PickGameFolder, game.DisplayName));
                                return selected is { } path ? await folders.RememberAsync(game, path) : null;
                            });
                        });
                        available.Add(vm);
                    }
                    IsDetecting = false;
                }

                async Task ChangeFolder(Func<Task<GameFolderResult?>> change)
                {
                    try
                    {
                        if (await change() is not { } result) return;
                        if (result.Status is GameFolderStatus.Saved or GameFolderStatus.Forgotten)
                        {
                            var installations = await DiscoverAsync(CancellationToken.None).ConfigureAwait(true);
                            if (d.IsDisposed) return;
                            Populate(installations);
                            var message = result.Status == GameFolderStatus.Saved ? UiText.ManualFolderSaved : UiText.ManualFolderForgotten;
                            notifications.ShowToast(message, ToastNotificationVariant.Success);
                            return;
                        }
                        var problem = result.Status switch
                        {
                            GameFolderStatus.AlreadyKnown => UiText.AlreadyDetected,
                            GameFolderStatus.InUse => UiText.GameFolderBusy,
                            _ when result.ExpectedFile.Length > 0 => string.Format(UiText.MissingGameFile, result.ExpectedFile),
                            _ => UiText.ManualFolderFailed,
                        };
                        await MessageBoxOkViewModel.Show(serviceProvider, UiText.IncorrectFolder, problem);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Could not update manual game location");
                        notifications.ShowToast(UiText.ManualFolderFailed, ToastNotificationVariant.Failure);
                    }
                }

                IsDetecting = true;
                DetectionStatus = UiText.GamesSearching;
                Observable.FromAsync(DiscoverAsync)
                    .OnUI()
                    .Subscribe(
                        Populate,
                        error =>
                        {
                            logger.LogWarning(error, "Could not detect installed games");
                            Populate((new GameDiscoveryResult([], HasErrors: true), []));
                        })
                    .DisposeWith(d);
            }
        );
    }

    private static OneOf<None, CreateLoadoutJob, UnmanageGameJob> GetJobRunningForGameInstallation(
        GameInstallation installation, IObservableCache<IJob, JobId> jobs)
    {
        foreach (var job in jobs.Items)
        {
            if (job.Status != JobStatus.Running) continue;

            if (job.Definition is CreateLoadoutJob createLoadoutJob && createLoadoutJob.Installation.Equals(installation)) return createLoadoutJob;
            if (job.Definition is UnmanageGameJob unmanageGameJob && unmanageGameJob.Installation.Equals(installation)) return unmanageGameJob;
        }

        return OneOf<None, CreateLoadoutJob, UnmanageGameJob>.FromT0(new None());
    }

    private static bool CanDeleteDownloads(IDb db, LibraryFile.ReadOnly[] files) =>
        files.All(file => db.CanEditArchive(file.AsLibraryItem().LibraryItemId));

    private async Task RemoveGame(GameInstallation installation, bool shouldDeleteDownloads, LibraryFile.ReadOnly[] filesToDelete, CollectionMetadata.ReadOnly[] collections)
    {
        if (shouldDeleteDownloads && !CanDeleteDownloads(_connection.Db, filesToDelete))
            throw new InvalidOperationException(UiText.ReadOnly);

        await _syncService.UnManage(installation);

        if (!shouldDeleteDownloads) return;
        await _libraryService.RemoveLibraryItems(filesToDelete.Select(file => file.AsLibraryItem()));

        foreach (var collection in collections)
        {
            await _collectionDownloader.DeleteCollection(collection);
        }
    }

    private static bool IsAvailable(GameInstallation installation)
    {
        if (installation.LocatorResult.Locator is not IManualGameFolders) return true;

        try
        {
            return installation.Locations.ToAbsolutePath(installation.Game.GetPrimaryFile(installation)).FileExists;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task AddGameHandler(GameInstallation installation, IGameWidgetViewModel vm)
    {
        // The user may have disconnected the disk after opening the page.
        if (installation.LocatorResult.Locator is IManualGameFolders && !await Task.Run(() => IsAvailable(installation)).ConfigureAwait(true))
        {
            await MessageBoxOkViewModel.Show(_serviceProvider, installation.Game.DisplayName, UiText.ManualGameUnavailable).ConfigureAwait(true);
            return;
        }

        vm.State = GameWidgetState.AddingGame;
        var loadout = await Task.Run(async () => await ManageGame(installation));

        // Check if there are external changes
        var changeEntries = GetExternalChangesItems(loadout);
        vm.State = GameWidgetState.ManagedGame;

        // Offer to clean them up
        if (changeEntries.Length > 0)
        {
            var (revert, doNothing, clean) = (ButtonDefinitionId.Cancel, ButtonDefinitionId.From("doNothing"), ButtonDefinitionId.Accept);
            var result = await ShowCleanGameFolderDialog(revert,
                doNothing,
                clean,
                changeEntries,
                installation
            );

            if (result == revert)
            {
                // Revert the loadout creation
                vm.State = GameWidgetState.RemovingGame;
                await Task.Run(async () => await _syncService.UnManage(installation, cleanGameFolder: false));
                vm.State = GameWidgetState.DetectedGame;
                return;
            }
            if (result == clean)
            {
                vm.State = GameWidgetState.AddingGame;
                await CleanGameFolder(installation, loadout);
                vm.State = GameWidgetState.ManagedGame;
            }

            // do nothing, so keep the files
        }
        NavigateToLoadoutLibrary(_connection, installation);
    }

    private LoadoutItemWithTargetPath.ReadOnly[] GetExternalChangesItems(Loadout.ReadOnly loadout)
    {
        var db = _connection.Db;
        if (!LoadoutOverridesGroup.FindByOverridesFor(db, loadout.Id).TryGetFirst(out var overrideGroup))
            return [];

        return overrideGroup.AsLoadoutItemGroup().Children.OfTypeLoadoutItemWithTargetPath().ToArray();
    }

    private async Task<ButtonDefinitionId> ShowCleanGameFolderDialog(
        ButtonDefinitionId revert,
        ButtonDefinitionId doNothing,
        ButtonDefinitionId clean,
        LoadoutItemWithTargetPath.ReadOnly[] changeEntries,
        GameInstallation installation)
    {
        var markdownVm = _serviceProvider.GetRequiredService<IMarkdownRendererViewModel>();
        markdownVm.Contents = string.Format(UiText.ExistingFiles, changeEntries.Length);

        var dialog = DialogFactory.CreateStandardDialog(
            title: string.Format(UiText.UncleanFolder, installation.Game.DisplayName),
            new StandardDialogParameters()
            {
                Markdown = markdownVm,
            },
            buttonDefinitions:
            [
                new DialogButtonDefinition(UiText.Cancel, revert),
                new DialogButtonDefinition(UiText.KeepExisting, doNothing, ButtonAction.Reject),
                new DialogButtonDefinition(UiText.CleanFolder, clean, ButtonAction.Accept, ButtonStyling.Primary),
            ]
        );

        return (await _windowManager.ShowDialog(dialog, DialogWindowType.Modal)).ButtonId;
    }

    private async Task CleanGameFolder(GameInstallation installation, Loadout.ReadOnly loadout)
    {
        var db = _connection.Db;
        loadout = db.RequireWritableProfile(loadout.LoadoutId);
        if (!loadout.InstallationInstance.Equals(installation)) throw new InvalidOperationException(UiText.ReadOnly);
        var changeEntries = GetExternalChangesItems(loadout);
        using var tx = _connection.BeginTransaction();
        tx.ProtectProfile(db, loadout.LoadoutId);

        // Remove items from External Changes mod
        foreach (var entry in changeEntries)
        {
            tx.ProtectItem(db, entry.Id, loadout.LoadoutId);
            tx.Delete(entry.Id, recursive: false);
        }
        await tx.Commit();

        loadout = _connection.Db.RequireWritableProfile(loadout.LoadoutId);
        if (!loadout.InstallationInstance.Equals(installation)) throw new InvalidOperationException(UiText.ReadOnly);
        var game = installation.GetGame();
        var syncer = game.Synchronizer;

        // Apply clean state to game folder
        await syncer.Synchronize(loadout).ConfigureAwait(false);
    }

    private async Task<Loadout.ReadOnly> ManageGame(GameInstallation installation)
    {
        return await _loadoutManager.CreateLoadout(installation);
    }

    private Optional<LoadoutId> GetLoadout(IConnection conn, GameInstallation installation)
    {
        if (!_gameRegistry.TryGetMetadata(installation, out var metadata)) return Optional<LoadoutId>.None;
        if (metadata.Contains(GameInstallMetadata.LastSyncedLoadout) && conn.Db.CanEditProfile(metadata.LastSyncedLoadout.LoadoutId))
        {
            return metadata.LastSyncedLoadout.LoadoutId;
        }

        // no applied loadout, return the first one
        var loadout = Loadout.All(conn.Db).FirstOrOptional(loadout => loadout.IsVisibleProfile() && loadout.InstallationInstance.Equals(installation));
        return loadout.HasValue ? loadout.Value.LoadoutId : Optional<LoadoutId>.None;
    }

    private void NavigateToLoadoutLibrary(IConnection conn, GameInstallation installation)
    {
        var fistLoadout = GetLoadout(conn, installation);
        if (!fistLoadout.HasValue) return;
        var loadoutId = fistLoadout.Value;
        Dispatcher.UIThread.Invoke(() =>
            {
                var workspaceController = _windowManager.ActiveWorkspaceController;

                workspaceController.ChangeOrCreateWorkspaceByContext(
                    context => context.LoadoutId == loadoutId,
                    () => new PageData
                    {
                        FactoryId = LibraryPageFactory.StaticId,
                        Context = new LibraryPageContext()
                        {
                            LoadoutId = loadoutId,
                        },
                    },
                    () => new LoadoutContext
                    {
                        LoadoutId = loadoutId,
                    }
                );
            }
        );
    }
}
