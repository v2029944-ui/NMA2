using System.Collections.ObjectModel;
using Avalonia.Controls;
using DynamicData;
using Humanizer.Bytes;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Files.Diff;
using NexusMods.App.UI.Controls.Trees.Files;
using NexusMods.App.UI.Helpers.TreeDataGrid;
using NexusMods.App.UI.Resources;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Paths.Trees.Traits;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Trees;
using NexusMods.UI.Sdk;

namespace NexusMods.App.UI.Controls.Trees;

public class DiffTreeViewModel : AViewModel<IFileTreeViewModel>, IFileTreeViewModel
{
    private readonly LoadoutId _loadoutId;
    private readonly ISynchronizerService _syncService;
    private readonly IConnection _conn;
    private readonly SourceCache<IFileTreeNodeViewModel, GamePath> _treeSourceCache;
    private readonly ReadOnlyObservableCollection<IFileTreeNodeViewModel> _items;

    private readonly ReadOnlyObservableCollection<string> _statusBarStrings;
    private readonly SourceList<string> _statusBarSourceList;

    public ITreeDataGridSource<IFileTreeNodeViewModel> TreeSource { get; }
    public ReadOnlyObservableCollection<string> StatusBarStrings => _statusBarStrings;


    public DiffTreeViewModel(LoadoutId loadoutId, ISynchronizerService syncService, IConnection conn)
    {
        _loadoutId = loadoutId;
        _syncService = syncService;
        _conn = conn;

        _treeSourceCache = new SourceCache<IFileTreeNodeViewModel, GamePath>(entry => entry.Key);
        _statusBarSourceList = new SourceList<string>();

        _treeSourceCache.Connect()
            .OnUI()
            .TransformToTree(model => model.ParentKey)
            .Transform(node => node.Item.Initialize(node))
            .Bind(out _items)
            .Subscribe();

        _statusBarSourceList.Connect()
            .OnUI()
            .Bind(out _statusBarStrings)
            .Subscribe();

        TreeSource = CreateTreeSource(_items);
    }

    public async Task RefreshAsync()
    {
        var loadout = Loadout.Load(_conn.Db, _loadoutId);
        if (!loadout.IsValid())
        {
            throw new KeyNotFoundException($"Loadout with ID {_loadoutId} not found.");
        }

        var diffTree = await _syncService.GetApplyDiffTreeAsync(loadout);

        var (nodes, status) = BuildPreview(diffTree, loadout.InstallationInstance);
        _treeSourceCache.Edit(list =>
        {
            list.Clear();
            list.AddOrUpdate(nodes);
        });
        _statusBarSourceList.Edit(list =>
        {
            list.Clear();
            list.AddRange(status);
        });
    }

    internal static (Dictionary<GamePath, IFileTreeNodeViewModel> Nodes, string[] Status) BuildPreview(
        FileDiffTree diffTree, GameInstallation installation)
    {
        Dictionary<GamePath, IFileTreeNodeViewModel> fileViewModelNodes = [];

        uint loadoutFileCount = 0;
        ulong loadoutFileSize = 0;
        uint diskFileCount = 0;
        ulong diskFileSize = 0;
        uint addedFileCount = 0;
        uint modifiedFileCount = 0;
        uint deletedFileCount = 0;
        ulong operationSize = 0;

        foreach (var rootNode in diffTree.GetRoots())
        {
            var key = rootNode.GamePath();
            var path = installation.Locations.ToAbsolutePath(key);
            fileViewModelNodes.Add(key, new FileTreeNodeViewModel(
                RootLabel(installation, key.LocationId, path), key,
                IFileTreeViewModel.RootParentGamePath, false, 0, 0)
            {
                FullPath = path.ToString(),
                IsExpanded = true,
            });
        }

        // A directory's value can refer to a file below it. Aggregate only the leaves.
        foreach (var directory in diffTree.GetAllDescendentDirectories())
        {
            var key = directory.GamePath();
            var parent = directory.Parent()?.GamePath() ?? IFileTreeViewModel.RootParentGamePath;
            fileViewModelNodes.Add(key, new FileTreeNodeViewModel(key, parent, false, 0, 0));
        }

        // Add all files 
        foreach (var diffEntry in diffTree.GetAllDescendentFiles())
        {
            var gamePath = diffEntry.GamePath();
            var parentPath = diffEntry.Parent()?.GamePath() ?? IFileTreeViewModel.RootParentGamePath;
            var fileSize = diffEntry.Item.Value.Size.Value;
            var changeType = diffEntry.Item.Value.ChangeType;
            var model = new FileTreeNodeViewModel(gamePath,
                parentPath,
                diffEntry.IsFile(),
                fileSize,
                0u,
                changeType
            );

            // Update all parent folders with the file size and file count
            foreach (var parent in gamePath.GetAllParents().Skip(1))
            {
                var parentNode = fileViewModelNodes[parent];
                parentNode.FileSize += fileSize;
                if (parentNode.FileCount == 0)
                    parentNode.ChangeType = changeType;
                else if (parentNode.ChangeType != changeType)
                    parentNode.ChangeType = FileChangeType.Modified;
                parentNode.FileCount++;
                if (changeType != FileChangeType.None)
                    parentNode.IsExpanded = true;
            }

            // Update the counters
            if (changeType != FileChangeType.Removed)
            {
                // File is part of loadout
                loadoutFileCount++;
                loadoutFileSize += fileSize;
            }

            if (changeType != FileChangeType.Added)
            {
                // File is part of disk
                diskFileCount++;
                diskFileSize += diffEntry.Item.Value.OriginalSize?.Value ?? fileSize;
            }

            if (changeType != FileChangeType.None)
                operationSize += fileSize;

            addedFileCount += changeType == FileChangeType.Added ? 1u : 0u;
            modifiedFileCount += changeType == FileChangeType.Modified ? 1u : 0u;
            deletedFileCount += changeType == FileChangeType.Removed ? 1u : 0u;

            fileViewModelNodes.Add(gamePath, model);
        }

        string[] status =
        [
            string.Format(Language.DiffTreeViewModel_StatusBar__File_Loadout_Disk,
                loadoutFileCount, ByteSize.FromBytes(loadoutFileSize),
                diskFileCount, ByteSize.FromBytes(diskFileSize)),
            string.Format(Language.DiffTreeViewModel_StatusBar__Apply_changes,
                addedFileCount, modifiedFileCount, deletedFileCount),
            string.Format(Language.DiffTreeViewModel_StatusBar__Data_to_process___0_,
                ByteSize.FromBytes(operationSize)),
        ];
        return (fileViewModelNodes, status);
    }

    private static string RootLabel(GameInstallation installation, LocationId location, AbsolutePath path)
    {
        if (location == LocationId.Game)
            return string.Format(UiText.PreviewGameFolder, installation.Game.DisplayName);

        var local = path.FileSystem.GetKnownPath(KnownPath.LocalApplicationDataDirectory);
        if (path.InFolder(local))
            return $"%LOCALAPPDATA%/{path.RelativeTo(local)}";

        return $"{path.Parent.FileName}/{path.FileName}";
    }

    internal static HierarchicalTreeDataGridSource<IFileTreeNodeViewModel> CreateTreeSource(
        ReadOnlyObservableCollection<IFileTreeNodeViewModel> treeRoots)
    {
        return new HierarchicalTreeDataGridSource<IFileTreeNodeViewModel>(treeRoots)
        {
            Columns =
            {
                FileTreeNodeViewModel.CreateTreeSourceNameColumn(),
                FileTreeNodeViewModel.CreateTreeSourceStateColumn(),
                FileTreeNodeViewModel.CreateTreeSourceSizeColumn(),
                FileTreeNodeViewModel.CreateTreeSourceFileCountColumn(),
            },
        };
    }
}
