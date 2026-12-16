using NexusMods.Sdk.Localization;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reactive.Linq;
using Avalonia.Controls.Models.TreeDataGrid;
using Avalonia.Platform.Storage;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Sdk.Settings;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Dialog;
using NexusMods.App.UI.Dialog.Standard;
using NexusMods.App.UI.Dialog.Enums;
using NexusMods.App.UI.Extensions;
using NexusMods.App.UI.Overlays;
using NexusMods.App.UI.Pages.Library;
using NexusMods.App.UI.Pages.LibraryPage.Collections;
using NexusMods.App.UI.Resources;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.Collections;
using NexusMods.UI.Sdk.Icons;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Networking.NexusWebApi.UpdateFilters;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Sdk;
using NexusMods.UI.Sdk.Dialog;
using NexusMods.UI.Sdk.Dialog.Enums;
using ObservableCollections;
using OneOf;
using R3;
using ReactiveUI;
using ReactiveUI.Fody.Helpers;
using NexusMods.Sdk.Library;

namespace NexusMods.App.UI.Pages.LibraryPage;

public class LibraryViewModel : APageViewModel<ILibraryViewModel>, ILibraryViewModel
{
    private readonly IConnection _connection;
    private readonly ILibraryService _libraryService;

    public string EmptyLibrarySubtitleText { get; }

    public ReactiveCommand<Unit> UpdateAllCommand { get; }
    public ReactiveCommand<Unit> RefreshUpdatesCommand { get; }
    public ReactiveCommand<Unit> InstallSelectedItemsCommand { get; }

    public ReactiveCommand<Unit> InstallSelectedItemsWithAdvancedInstallerCommand { get; }

    public ReactiveCommand<Unit> UpdateSelectedItemsCommand { get; }
    
    public ReactiveCommand<Unit> UpdateAndKeepOldSelectedItemsCommand { get; }

    public ReactiveCommand<Unit> RemoveSelectedItemsCommand { get; }
    
    public ReactiveCommand<Unit> DeselectItemsCommand { get; }

    public ReactiveCommand<Unit> OpenFilePickerCommand { get; }

    public ReactiveCommand<Unit> OpenNexusModsCommand { get; }
    public ReactiveCommand<Unit> OpenNexusModsCollectionsCommand { get; }

    [Reactive] public int SelectionCount { get; private set; }
    
    [Reactive] public int UpdatableSelectionCount { get; private set; }
    
    [Reactive] public bool HasAnyUpdatesAvailable { get; private set; }

    [Reactive] public bool IsUpdatingAll { get; private set; }

    [Reactive] public IStorageProvider? StorageProvider { get; set; }

    private readonly IServiceProvider _serviceProvider;
    private readonly ILibraryItemInstaller _advancedInstaller;
    private readonly IGameDomainToGameIdMappingCache _gameIdMappingCache;
    private readonly Loadout.ReadOnly _loadout;
    private readonly IModUpdateService _modUpdateService;
    private readonly IWindowNotificationService _notificationService;
    private readonly ILoadoutManager _loadoutManager;

    public LibraryTreeDataGridAdapter Adapter { get; }
    private ReadOnlyObservableCollection<ICollectionCardViewModel> _collections = new([]);
    public ReadOnlyObservableCollection<ICollectionCardViewModel> Collections => _collections;

    private ReadOnlyObservableCollection<InstallationTarget> _installationTargets = new([]);
    public ReadOnlyObservableCollection<InstallationTarget> InstallationTargets => _installationTargets;

    [Reactive] public InstallationTarget? SelectedInstallationTarget { get; set; }

    public LibraryViewModel(
        IWindowManager windowManager,
        IServiceProvider serviceProvider,
        IGameDomainToGameIdMappingCache gameIdMappingCache,
        LoadoutId loadoutId) : base(windowManager)
    {
        _serviceProvider = serviceProvider;
        _gameIdMappingCache = gameIdMappingCache;
        _libraryService = serviceProvider.GetRequiredService<ILibraryService>();
        _connection = serviceProvider.GetRequiredService<IConnection>();
        _modUpdateService = serviceProvider.GetRequiredService<IModUpdateService>();
        _notificationService = serviceProvider.GetRequiredService<IWindowNotificationService>();
        _loadoutManager = serviceProvider.GetRequiredService<ILoadoutManager>();

        var collectionDownloader = new CollectionDownloader(serviceProvider);
        var tileImagePipeline = ImagePipelines.GetCollectionTileImagePipeline(serviceProvider);
        var userAvatarPipeline = ImagePipelines.GetUserAvatarPipeline(serviceProvider);

        var loadout = Loadout.Load(_connection.Db, loadoutId);
        var libraryFilter = new LibraryFilter(loadout, loadout.InstallationInstance.Game);
        
        Adapter = new LibraryTreeDataGridAdapter(serviceProvider, libraryFilter);

        _advancedInstaller = serviceProvider.GetRequiredKeyedService<ILibraryItemInstaller>("AdvancedManualInstaller_Direct");

        TabTitle = Language.LibraryPageTitle;
        TabIcon = IconValues.LibraryOutline;
        
        _loadout = Loadout.Load(_connection.Db, loadoutId.Value);
        var game = _loadout.InstallationInstance.Game;

        EmptyLibrarySubtitleText = string.Format(Language.FileOriginsPageViewModel_EmptyLibrarySubtitleText, game.DisplayName);

        DeselectItemsCommand = new ReactiveCommand<Unit>(_ =>
        {
            Adapter.ClearSelection();
        });

        RefreshUpdatesCommand = new ReactiveCommand<Unit>(
            executeAsync: (_, token) => RefreshUpdates(token),
            awaitOperation: AwaitOperation.Switch
        );

        // Create an observable that determines when UpdateAll can execute
        var canUpdateAll = this.WhenAnyValue(vm => vm.IsUpdatingAll)
            .ToObservable()
            .Select(isUpdating => !isUpdating);

        UpdateAllCommand = canUpdateAll.ToReactiveCommand<Unit>(
            executeAsync: (_, cancellationToken) => UpdateAllItems(cancellationToken),
            awaitOperation: AwaitOperation.Sequential,
            initialCanExecute: true,
            configureAwait: false
        );

        var hasSelection = Adapter.SelectedModels
            .ObserveCountChanged()
            .Select(count => count > 0);
        
        InstallSelectedItemsCommand = hasSelection.ToReactiveCommand<Unit>(
            executeAsync: (_, cancellationToken) => InstallSelectedItems(useAdvancedInstaller: false, cancellationToken),
            awaitOperation: AwaitOperation.Parallel,
            initialCanExecute: false,
            configureAwait: false
        );

        InstallSelectedItemsWithAdvancedInstallerCommand = hasSelection.ToReactiveCommand<Unit>(
            executeAsync: (_, cancellationToken) => InstallSelectedItems(useAdvancedInstaller: true, cancellationToken),
            awaitOperation: AwaitOperation.Parallel,
            initialCanExecute: false,
            configureAwait: false
        );

        var hasUpdatableSelection = Adapter.SelectedModels
            .ObserveCountChanged()
            .Select(_ => GetSelectedModelsWithUpdates().Any());

        var canUpdateSelected = R3.Observable.CombineLatest(
            hasUpdatableSelection,
            this.WhenAnyValue(vm => vm.IsUpdatingAll).ToObservable(),
            (hasUpdates, isUpdatingAll) => hasUpdates && !isUpdatingAll
        );

        UpdateSelectedItemsCommand = canUpdateSelected.ToReactiveCommand<Unit>(
            executeAsync: (_, cancellationToken) => UpdateSelectedItems(cancellationToken),
            awaitOperation: AwaitOperation.Parallel,
            initialCanExecute: false,
            configureAwait: false
        );

        var canUpdateAndKeepOldSelected = R3.Observable.CombineLatest(
            hasUpdatableSelection,
            this.WhenAnyValue(vm => vm.IsUpdatingAll).ToObservable(),
            (hasUpdates, isUpdatingAll) => hasUpdates && !isUpdatingAll
        );

        UpdateAndKeepOldSelectedItemsCommand = canUpdateAndKeepOldSelected.ToReactiveCommand<Unit>(
            executeAsync: (_, cancellationToken) => UpdateAndKeepOldSelectedItems(cancellationToken),
            awaitOperation: AwaitOperation.Parallel,
            initialCanExecute: false,
            configureAwait: false
        );

        RemoveSelectedItemsCommand = hasSelection.ToReactiveCommand<Unit>(
            executeAsync: (_, cancellationToken) => RemoveSelectedItems(cancellationToken),
            awaitOperation: AwaitOperation.Parallel,
            initialCanExecute: false,
            configureAwait: false
        );

        var canUseFilePicker = this.WhenAnyValue(vm => vm.StorageProvider)
            .ToObservable()
            .WhereNotNull()
            .Select(x => x.CanOpen);

        OpenFilePickerCommand = canUseFilePicker.ToReactiveCommand<Unit>(
            executeAsync: (_, cancellationToken) => AddFilesFromDisk(StorageProvider!, cancellationToken),
            awaitOperation: AwaitOperation.Parallel,
            initialCanExecute: true,
            configureAwait: false
        );

        var osInterop = serviceProvider.GetRequiredService<IOSInterop>();
        OpenNexusModsCommand = new ReactiveCommand<Unit>(execute: _ =>
        {
            var gameDomain = _gameIdMappingCache[game.NexusModsGameId.Value];
            var gameUri = NexusModsUrlBuilder.GetGameUri(gameDomain);
            osInterop.OpenUri(gameUri);
        });

        OpenNexusModsCollectionsCommand = new ReactiveCommand<Unit>(execute: _ =>
        {
            var gameDomain = _gameIdMappingCache[game.NexusModsGameId.Value];
            var gameUri = NexusModsUrlBuilder.GetBrowseCollectionsUri(gameDomain);
            osInterop.OpenUri(gameUri);
        });

        this.WhenActivated(disposables =>
        {
            Disposable.Create(this, static vm => vm.StorageProvider = null).AddTo(disposables);
            Adapter.Activate().AddTo(disposables);

            Adapter.MessageSubject.SubscribeAwait(
                onNextAsync: async (message, cancellationToken) =>
                {
                    await message.Match(
                        async installMessage =>
                        {
                            foreach (var id in installMessage.Ids)
                            {
                                var libraryItem = LibraryItem.Load(_connection.Db, id);
                                if (!libraryItem.IsValid()) continue;
                                await InstallLibraryItem(libraryItem, _loadout, GetInstallationTarget(), cancellationToken);
                            }
                        },
                        async updateAndReplaceMessage => await HandleUpdateAndReplaceMessage(updateAndReplaceMessage, cancellationToken),
                        async updateAndKeepOldMessage => await HandleUpdateAndKeepOldMessage(updateAndKeepOldMessage, cancellationToken),
                        async viewChangelogMessage => await HandleViewChangelogMessage(viewChangelogMessage, cancellationToken),
                        async viewModPageMessage => await HandleViewModPageMessage(viewModPageMessage, cancellationToken),
                        async hideUpdatesMessage => await HandleHideUpdatesMessage(hideUpdatesMessage, cancellationToken),
                        async deleteItemMessage => await HandleDeleteItemMessage(deleteItemMessage, cancellationToken)
                    );
                },
                awaitOperation: AwaitOperation.Parallel,
                configureAwait: false
            ).AddTo(disposables);

            LoadoutQueries2.MutableCollections(_connection, _loadout.LoadoutId)
                .Observe(r => r.GroupId)
                .Transform(r => new InstallationTarget(r.GroupId, r.Name))
                .SortBy(target => target.Id.Value.Value)
                .DistinctUntilChanged()
                .Bind(out _installationTargets)
                .Subscribe()
                .AddTo(disposables);

            CollectionRevisionMetadata.ObserveAll(_connection)
                .FilterImmutable(revision => revision.Collection.GameId == game.NexusModsGameId)
                .OnUI()
                .Transform(ICollectionCardViewModel (revision) => new CollectionCardViewModel(
                    collectionDownloader: collectionDownloader,
                    tileImagePipeline: tileImagePipeline,
                    userAvatarPipeline: userAvatarPipeline,
                    windowManager: WindowManager,
                    workspaceId: WorkspaceId,
                    revision: revision,
                    targetLoadout: _loadout)
                )
                .Bind(out _collections)
                .Subscribe()
                .AddTo(disposables);
            
            // Update the selection count based on the selected models
            Adapter.SelectedModels
                .ObserveChanged()
                .ObserveOnUIThreadDispatcher()
                .Subscribe(_ => 
                {
                    SelectionCount = GetSelectedIds().Length;
                    UpdatableSelectionCount = GetSelectedModelsWithUpdates().Count();
                })
                .AddTo(disposables);

            // Subscribe to mod update service to automatically track "has any updates" state
            _modUpdateService.HasAnyUpdatesObservable()
                .OnUI()
                .Subscribe(hasUpdates => HasAnyUpdatesAvailable = hasUpdates)
                .AddTo(disposables);

            // Scheduled checks are owned by the workbench and honor the account settings.
        });
    }

    private ValueTask HandleUpdateAndReplaceMessage(UpdateAndReplaceMessage message, CancellationToken token) =>
        ReviewUpdates([message.Updates], keepOld: false, token);

    private ValueTask HandleUpdateAndKeepOldMessage(UpdateAndKeepOldMessage message, CancellationToken token) =>
        ReviewUpdates([message.Updates], keepOld: true, token);

    private async ValueTask ReviewUpdates(IEnumerable<ModUpdatesOnModPage>? pages, bool keepOld, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var offers = pages?.SelectMany(page => page.FileMappings)
            .Where(x => x.NewerFiles.Length > 0 && x.File.IsValid() && x.NewestFile.IsValid())
            .Select(x => (File: x.File.Id, Target: x.NewestFile.Id)).ToHashSet();
        if (offers is { Count: 0 }) return;
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (token.IsCancellationRequested) return;
            if (Avalonia.Application.Current?.ApplicationLifetime is
                Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop &&
                desktop.MainWindow is MainWindow window)
                window.ReviewLibraryUpdates(_loadout.LoadoutId, offers, keepOld);
            else _notificationService.ShowToast(UiText.VLoadFail);
        });
    }

    private ValueTask HandleViewChangelogMessage(ViewChangelogMessage viewChangelogMessage, CancellationToken cancellationToken)
    {
/*
Note(sewer): This method currently sends you to the mod page due to technical limitations.
A summarised quote/explanation from myself below:

- On the site, there is no true 'per file' level changelog, but only a changelog at the mod page level currently.
    - The widget which shows the changes e.g. https://www.nexusmods.com/Core/Libs/Common/Widgets/ModChangeLogPopUp?mod_id=2347&game_id=1704&version=10.0.1 
      cannot be explicitly opened via hyperlink (due to a recent change on the site to block this).
    - From observation, I think those are automatically added when the user sets the version of the file to be the 
      same as the version of a changelog item made on the mod page.
- For rendering it myself: GraphQL API has a `changelogText` field for mod files.
    - When present, the values are listed in the form `#<ModChangelog:0x00007f060e21e880>` .
    - But there's no ModChangelog type or field anywhere in the autogenerated API docs.
    - I imagine you can manually hack this together by using V1 API, but code would be quickly obsolete.
- Some mod authors put the changelog in the file description; rather than on page level changelog.

After asking design, we're choosing to simply open the mod page for now.
*/
        return viewChangelogMessage.Id.Match(
            modPageMetadataId => OpenModPage(modPageMetadataId),
            libraryItemId => OpenModPage(new NexusModsLibraryItem.ReadOnly(_connection.Db, libraryItemId).ModPageMetadataId)
        );
    }

    private ValueTask HandleViewModPageMessage(ViewModPageMessage viewModPageMessage, CancellationToken cancellationToken)
    {
        return viewModPageMessage.Id.Match(
            modPageMetadataId => OpenModPage(modPageMetadataId),
            libraryItemId => OpenModPage(new NexusModsLibraryItem.ReadOnly(_connection.Db, libraryItemId).ModPageMetadataId)
        );
    }
    
    private async ValueTask HandleDeleteItemMessage(DeleteItemMessage deleteItemMessage, CancellationToken cancellationToken)
    {
        var ids = deleteItemMessage.Ids;
        if (ids.Length == 0) return;
        
        var toRemove = ids.Select(id => LibraryItem.Load(_connection.Db, id)).ToArray();
        if (toRemove.SelectMany(_libraryService.LoadoutsWithLibraryItem).Any(x => x.loadout.LoadoutKind == LoadoutKind.Checkpoint))
        {
            _notificationService.ShowToast(UiText.VCheckpointBlock);
            return;
        }
        await LibraryItemRemover.RemoveAsync(_connection, _serviceProvider.GetRequiredService<IOverlayController>(), _libraryService, toRemove);

        _notificationService.ShowToast(Language.ToastNotification_Items_deleted);
    }
    
    private async ValueTask HandleHideUpdatesMessage(HideUpdatesMessage hideUpdatesMessage, CancellationToken cancellationToken)
    {
        var modUpdateFilterService = _serviceProvider.GetRequiredService<IModUpdateFilterService>();

        await hideUpdatesMessage.Id.Match(
            async modPageId =>
            {
                // Handle hiding/showing updates for a mod page
                // First get all library items we have that come from the mod page.
                var allLibraryFilesForThisMod =  NexusModsLibraryItem.All(_connection.Db)
                    .Where(x => x.ModPageMetadataId == modPageId)
                    .Select(x => x.FileMetadata)
                    .ToArray();

                // Note(sewer):
                // Behaviour per captainsandypants (Slack).
                // 'If any children have updates set to hidden, then the parent should have "Show updates" as the menu item.
                // When selected, this will set all children to show updates.'
                //
                // We have to be careful here.
                // We have a list of ***current versions*** of files in the mod page.
                // We need to check if it's possible to update ***any of these current versions*** to a new file.
                //     👉 👉 So for each file we need to check if any of its versions is not ignored as an update.
                var modsWithUpdatesHidden = allLibraryFilesForThisMod.Where(x =>
                    {
                        // Checking all versions is not a bug, it is intended behaviour per design.
                        // Search 'That definition also means older versions should be excluded from update checks.' in Slack.
                        var newerFiles = RunUpdateCheck.GetAllVersionsForExistingFile(x).ToArray();
                        return newerFiles.All(newer => modUpdateFilterService.IsFileHidden(newer.Uid));
                    }
                ).ToArray();

                if (modsWithUpdatesHidden.Length > 0)
                {
                    var allVersionsOfLibraryItemsWithUpdatesHidden =
                        modsWithUpdatesHidden.SelectMany(RunUpdateCheck.GetAllVersionsForExistingFile)
                                             .Select(x => x.Uid);
                    await modUpdateFilterService.ShowFilesAsync(allVersionsOfLibraryItemsWithUpdatesHidden);
                }
                else
                {
                    var allVersionsOfAllFilesForThisMod = allLibraryFilesForThisMod
                        .SelectMany(RunUpdateCheck.GetAllVersionsForExistingFile)
                        .Select(x => x.Uid);
                    await modUpdateFilterService.HideFilesAsync(allVersionsOfAllFilesForThisMod);
                }
            },
            async libraryItemId =>
            {
                // Handle hiding/showing updates for a single file
                var libraryItem = NexusModsLibraryItem.Load(_connection.Db, libraryItemId);
                var fileMetadata = libraryItem.FileMetadata;
                var allVersions = RunUpdateCheck.GetAllVersionsForExistingFile(fileMetadata).ToArray();

                var areAllHidden = allVersions.All(x => modUpdateFilterService.IsFileHidden(x.Uid));

                if (areAllHidden)
                    await modUpdateFilterService.ShowFilesAsync(allVersions.Select(x => x.Uid));
                else
                    await modUpdateFilterService.HideFilesAsync(allVersions.Select(x => x.Uid));
            }
        );
    }

    private ValueTask OpenModPage(NexusModsModPageMetadataId modPageMetadataId)
    {
        var modPage = new NexusModsModPageMetadata.ReadOnly(_connection.Db, modPageMetadataId);
        var url = NexusModsUrlBuilder.GetModUri(modPage.GameDomain, modPage.Uid.ModId);
        var os = _serviceProvider.GetRequiredService<IOSInterop>();
        os.OpenUri(url);
        return ValueTask.CompletedTask;
    }

    // Note(sewer): ValueTask because of R3 constraints with ReactiveCommand API
    private async ValueTask RefreshUpdates(CancellationToken token) 
    {
        var game = _loadout.InstallationInstance.Game.NexusModsGameId;
        if (game.HasValue) await _modUpdateService.CheckAndUpdateModPages(token, notify: true, game: game.Value);
    }

    private async ValueTask InstallItems(LibraryItemId[] ids, LoadoutItemGroupId targetLoadoutGroup, bool useAdvancedInstaller, CancellationToken cancellationToken)
    {
        var db = _connection.Db;
        var items = ids
            .Select(id => LibraryItem.Load(db, id))
            .Where(x => x.IsValid())
            .ToArray();

        await Parallel.ForAsync(
            fromInclusive: 0,
            toExclusive: items.Length,
            body: (i, innerCancellationToken) => InstallLibraryItem(items[i], _loadout, targetLoadoutGroup, innerCancellationToken, useAdvancedInstaller),
            cancellationToken: cancellationToken
        );
        
        var targetCollection = LoadoutItem.Load(db, targetLoadoutGroup);
    }

    private LibraryItemId[] GetSelectedIds()
    {
        var ids = Adapter.SelectedModels
            .SelectMany(static model => GetLibraryItemIds(model))
            .Distinct()
            .ToArray();

        return ids;
    }
    
    private static IEnumerable<LibraryItemId> GetLibraryItemIds(CompositeItemModel<EntityId> itemModel)
    {
        return itemModel.Get<LibraryComponents.LibraryItemIds>(LibraryColumns.Actions.LibraryItemIdsComponentKey).ItemIds;
    }

    private IEnumerable<CompositeItemModel<EntityId>> GetSelectedModelsWithUpdates()
    {
        return Adapter.SelectedModels
            .Where(model =>
            {
                var updateComponent = model.GetOptional<LibraryComponents.UpdateAction>(LibraryColumns.Actions.UpdateComponentKey);
                return updateComponent.HasValue && updateComponent.Value.NewFiles.Value.HasAnyUpdates;
            });
    }

    private LoadoutItemGroupId GetInstallationTarget() => (SelectedInstallationTarget?.Id ?? _installationTargets[0].Id).Value;

    private ValueTask InstallSelectedItems(bool useAdvancedInstaller, CancellationToken cancellationToken)
    {
        return InstallItems(GetSelectedIds(), GetInstallationTarget(), useAdvancedInstaller, cancellationToken);
    }

    private async ValueTask InstallLibraryItem(
        LibraryItem.ReadOnly libraryItem,
        LoadoutId loadout,
        LoadoutItemGroupId targetLoadoutGroup,
        CancellationToken cancellationToken,
        bool useAdvancedInstaller = false)
    {
        try
        {
            await _loadoutManager.InstallItem(libraryItem, loadout, parent: targetLoadoutGroup, installer: useAdvancedInstaller ? _advancedInstaller : null);
            var targetCollection  = LoadoutItem.Load(_connection.Db, targetLoadoutGroup);
        }
        catch (OperationCanceledException)
        {
            // User cancelled the installation - this is expected behavior, don't show error
            var logger = _serviceProvider.GetRequiredService<ILogger<LibraryViewModel>>();
            logger.LogInformation("Installation of {LibraryItem} was cancelled by user", libraryItem.Name);
        }
    }

    private async ValueTask RemoveSelectedItems(CancellationToken cancellationToken)
    {
        var db = _connection.Db;
        var toRemove = GetSelectedIds().Select(id => LibraryItem.Load(db, id)).ToArray();
        if (toRemove.SelectMany(_libraryService.LoadoutsWithLibraryItem).Any(x => x.loadout.LoadoutKind == LoadoutKind.Checkpoint))
        {
            _notificationService.ShowToast(UiText.VCheckpointBlock);
            return;
        }
        await LibraryItemRemover.RemoveAsync(_connection, _serviceProvider.GetRequiredService<IOverlayController>(), _libraryService, toRemove);
        
        _notificationService.ShowToast(Language.ToastNotification_Items_deleted);
    }

    private async ValueTask AddFilesFromDisk(IStorageProvider storageProvider, CancellationToken cancellationToken)
    {
        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = true,
            Title = Language.LoadoutGridView_AddMod_FilePicker_Title,
            FileTypeFilter =
            [
                // TODO: fetch from some service
                new FilePickerFileType(Language.LoadoutGridView_AddMod_FileType_Archive)
                {
                    Patterns = ["*.zip", "*.7z", "*.rar"],
                },
            ],
        });

        var paths = files
            .Select(file => file.TryGetLocalPath())
            .NotNull()
            .Select(path => FileSystem.Shared.FromUnsanitizedFullPath(path))
            .Where(path => path.FileExists)
            .ToArray();

        await Parallel.ForAsync(
            fromInclusive: 0,
            toExclusive: paths.Length,
            body: async (i, innerCancellationToken) =>
            {
                var path = paths[i];
                await _libraryService.AddLocalFile(path);
            },
            cancellationToken: cancellationToken
        );
    }

    private ValueTask UpdateSelectedItems(CancellationToken token) => ReviewSelection(keepOld: false, token);

    private ValueTask UpdateAndKeepOldSelectedItems(CancellationToken token) => ReviewSelection(keepOld: true, token);

    private ValueTask ReviewSelection(bool keepOld, CancellationToken token)
    {
        var offers = GetSelectedModelsWithUpdates()
            .Select(model => model.GetOptional<LibraryComponents.UpdateAction>(LibraryColumns.Actions.UpdateComponentKey))
            .Where(update => update.HasValue).Select(update => update.Value.NewFiles.Value);
        return ReviewUpdates(offers, keepOld, token);
    }

    private async ValueTask UpdateAllItems(CancellationToken token)
    {
        IsUpdatingAll = true;
        try { await ReviewUpdates(pages: null, keepOld: false, token); }
        finally { IsUpdatingAll = false; }
    }
}

public readonly record struct InstallMessage(LibraryItemId[] Ids);
public readonly record struct UpdateAndReplaceMessage(ModUpdatesOnModPage Updates, CompositeItemModel<EntityId> TreeNode);
public readonly record struct UpdateAndKeepOldMessage(ModUpdatesOnModPage Updates, CompositeItemModel<EntityId> TreeNode);
public readonly record struct ViewChangelogMessage(OneOf<NexusModsModPageMetadataId, NexusModsLibraryItemId> Id);
public readonly record struct ViewModPageMessage(OneOf<NexusModsModPageMetadataId, NexusModsLibraryItemId> Id);
public readonly record struct HideUpdatesMessage(OneOf<NexusModsModPageMetadataId, NexusModsLibraryItemId> Id);
public readonly record struct DeleteItemMessage(LibraryItemId[] Ids);

public class LibraryTreeDataGridAdapter :
    TreeDataGridAdapter<CompositeItemModel<EntityId>, EntityId>,
    ITreeDataGirdMessageAdapter<OneOf<InstallMessage, UpdateAndReplaceMessage, UpdateAndKeepOldMessage, ViewChangelogMessage, ViewModPageMessage, HideUpdatesMessage, DeleteItemMessage>>
{
    private readonly ILibraryDataProvider[] _libraryDataProviders;
    private readonly LibraryFilter _libraryFilter;
    private readonly IConnection _connection;

    public Subject<OneOf<InstallMessage, UpdateAndReplaceMessage, UpdateAndKeepOldMessage, ViewChangelogMessage, ViewModPageMessage, HideUpdatesMessage, DeleteItemMessage>> MessageSubject { get; } = new();

    public LibraryTreeDataGridAdapter(IServiceProvider serviceProvider, LibraryFilter libraryFilter) : base(serviceProvider)
    {
        _libraryFilter = libraryFilter;
        _libraryDataProviders = serviceProvider.GetServices<ILibraryDataProvider>().ToArray();
        _connection = serviceProvider.GetRequiredService<IConnection>();
    }

    protected override IObservable<IChangeSet<CompositeItemModel<EntityId>, EntityId>> GetRootsObservable(bool viewHierarchical)
    {
        return _libraryDataProviders.Select(x => x.ObserveLibraryItems(_libraryFilter)).MergeChangeSets();
    }

    protected override void BeforeModelActivationHook(CompositeItemModel<EntityId> model)
    {
        base.BeforeModelActivationHook(model);

        model.SubscribeToComponentAndTrack<LibraryComponents.InstallAction, LibraryTreeDataGridAdapter>(
            key: LibraryColumns.Actions.InstallComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.CommandInstall.Subscribe((self, itemModel, component), static (_, state) =>
            {
                var (self, model, component) = state;
                var ids = GetLibraryItemIds(model).ToArray();

                self.MessageSubject.OnNext(new InstallMessage(ids));
            })
        );

        model.SubscribeToComponentAndTrack<LibraryComponents.UpdateAction, LibraryTreeDataGridAdapter>(
            key: LibraryColumns.Actions.UpdateComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.CommandUpdateAndKeepOld
                .SubscribeOnUIThreadDispatcher() // Update payload may expand row for free users, requiring UI thread.
                .Subscribe((self, itemModel, component), static (_, state) =>
            {
                var (self, model, component) = state;
                var newFile = component.NewFiles.Value;
                self.MessageSubject.OnNext(new UpdateAndKeepOldMessage(newFile, model));
            })
        );

        model.SubscribeToComponentAndTrack<LibraryComponents.UpdateAction, LibraryTreeDataGridAdapter>(
            key: LibraryColumns.Actions.UpdateComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.CommandUpdateAndReplace
                .SubscribeOnUIThreadDispatcher() // Update payload may expand row for free users, requiring UI thread.
                .Subscribe((self, itemModel, component), static (_, state) =>
            {
                var (self, model, component) = state;
                var newFile = component.NewFiles.Value;
                self.MessageSubject.OnNext(new UpdateAndReplaceMessage(newFile, model));
            })
        );

        static OneOf<NexusModsModPageMetadataId, NexusModsLibraryItemId> GetModPageIdOneOfType(IDb db, EntityId entityId)
        {
            var modPageMetadata = NexusModsModPageMetadata.Load(db, entityId);
            if (modPageMetadata.IsValid())
                return OneOf<NexusModsModPageMetadataId, NexusModsLibraryItemId>.FromT0(modPageMetadata.Id);
                
            // Try to load as NexusModsLibraryItem
            var libraryItem = NexusModsLibraryItem.Load(db, entityId);
            if (libraryItem.IsValid())
                return OneOf<NexusModsModPageMetadataId, NexusModsLibraryItemId>.FromT1(libraryItem.Id);
            
            throw new Exception("Unknown type of entity for ViewChangelogAction: " + entityId);
        }

        model.SubscribeToComponentAndTrack<LibraryComponents.ViewChangelogAction, LibraryTreeDataGridAdapter>(
            key: LibraryColumns.Actions.ViewChangelogComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.CommandViewChangelog.Subscribe((self, itemModel, component), static (_, state) =>
            {
                var (self, model, _) = state;
                var entityId = model.Key;
                
                self.MessageSubject.OnNext(new ViewChangelogMessage(GetModPageIdOneOfType(self._connection.Db, entityId)));
            })
        );

        model.SubscribeToComponentAndTrack<SharedComponents.ViewModPageAction, LibraryTreeDataGridAdapter>(
            key: LibraryColumns.Actions.ViewModPageComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.CommandViewModPage.Subscribe((self, itemModel, component), static (_, state) =>
            {
                var (self, model, _) = state;
                var entityId = model.Key;

                self.MessageSubject.OnNext(new ViewModPageMessage(GetModPageIdOneOfType(self._connection.Db, entityId)));
            })
        );
        
        model.SubscribeToComponentAndTrack<LibraryComponents.DeleteItemAction, LibraryTreeDataGridAdapter>(
            key: LibraryColumns.Actions.DeleteItemComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.CommandDeleteItem.Subscribe((self, itemModel, component), static (_, state) =>
            {
                var (self, model, component) = state;
                var ids = GetLibraryItemIds(model).ToArray();

                self.MessageSubject.OnNext(new DeleteItemMessage(ids));
            })
        );

        model.SubscribeToComponentAndTrack<LibraryComponents.HideUpdatesAction, LibraryTreeDataGridAdapter>(
            key: LibraryColumns.Actions.HideUpdatesComponentKey,
            state: this,
            factory: static (self, itemModel, component) => component.CommandHideUpdates.Subscribe((self, itemModel, component), static (_, state) =>
            {
                var (self, model, _) = state;
                var entityId = model.Key;

                self.MessageSubject.OnNext(new HideUpdatesMessage(GetModPageIdOneOfType(self._connection.Db, entityId)));
            })
        );
    }
    
    private static IEnumerable<LibraryItemId> GetLibraryItemIds(CompositeItemModel<EntityId> itemModel)
    {
        return itemModel.Get<LibraryComponents.LibraryItemIds>(LibraryColumns.Actions.LibraryItemIdsComponentKey).ItemIds;
    }

    protected override IColumn<CompositeItemModel<EntityId>>[] CreateColumns(bool viewHierarchical)
    {
        var nameColumn = ColumnCreator.Create<EntityId, SharedColumns.Name>();

        return
        [
            viewHierarchical ? ITreeDataGridItemModel<CompositeItemModel<EntityId>, EntityId>.CreateExpanderColumn(nameColumn) : nameColumn,
            ColumnCreator.Create<EntityId, LibraryColumns.ItemVersion>(),
            ColumnCreator.Create<EntityId, SharedColumns.ItemSize>(),
            ColumnCreator.Create<EntityId, LibraryColumns.DownloadedDate>(sortDirection: ListSortDirection.Descending),
            ColumnCreator.Create<EntityId, SharedColumns.InstalledDate>(),
            ColumnCreator.Create<EntityId, LibraryColumns.Collections>(),
            ColumnCreator.Create<EntityId, LibraryColumns.Actions>(),
        ];
    }

    private bool _isDisposed;
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_isDisposed)
        {
            MessageSubject.Dispose();
            _isDisposed = true;
        }

        base.Dispose(disposing);
    }
}
