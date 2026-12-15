using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Paths.Trees;
using NexusMods.Paths.Trees.Traits;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Games.RedEngine.ModInstallers;

public class SimpleOverlayModInstaller : ALibraryArchiveInstaller
{
    
    public SimpleOverlayModInstaller(IServiceProvider serviceProvider) : 
        base(serviceProvider, serviceProvider.GetRequiredService<ILogger<SimpleOverlayModInstaller>>())
    {
    }

    private static readonly RelativePath[] RootPaths =
    [
        "bin/x64",
        "engine",
        "r6",
        "red4ext",
        "archive/pc/mod",
    ];

    public override ValueTask<InstallerResult> ExecuteAsync(
        LibraryArchive.ReadOnly libraryArchive,
        LoadoutItemGroup.New loadoutGroup,
        ITransaction tx,
        Loadout.ReadOnly loadout,
        CancellationToken cancellationToken)
    {
        var tree = LibraryArchiveTreeExtensions.GetTree(libraryArchive);
        
        // Note: Expected search space here is small, highest expected overhead is in FindSubPathRootsByKeyUpward.
        // Find all paths which match a known base/root directory.
        var roots = RootPaths
            .SelectMany(x => tree.FindSubPathRootsByKeyUpward(x.Parts.ToArray()))
            .OrderBy(node => node.Depth())
            .ToArray();

        // Plan all target paths first. An archive with two wrappers that map to the
        // same file needs the user's decision in the advanced installer.
        var plan = new Dictionary<RelativePath, LibraryArchiveTree>();
        var known = roots.Select(node => node.Item.Path).ToHashSet();
        foreach (var node in roots.TakeWhile(node => node.Depth() == roots[0].Depth()))
        foreach (var file in node.Item.GetFiles<LibraryArchiveTree, RelativePath>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = file.Item.Path.DropFirst(node.Depth() - 1);
            if (!plan.TryAdd(target, file.Item) && plan[target].Path != file.Item.Path)
                return ValueTask.FromResult<InstallerResult>(new NotSupported(Reason: "Ambiguous target path"));
        }

        // A CET archive can contain just ModName/init.lua and its data. Require a
        // named directory outside all regular roots. Nested scripts stay in the mod.
        RelativePath cet = "bin/x64/plugins/cyber_engine_tweaks/mods";
        var files = tree.GetFiles().Select(node => node.Item).ToArray();
        var candidates = files.Where(file => file.FileName == "init.lua" && file.Path.Parent != RelativePath.Empty)
            .Select(file => file.Path.Parent)
            .Where(folder => !folder.GetAllParents().Any(known.Contains))
            .ToHashSet();
        if (candidates.Count > 0)
        {
            var mods = candidates.Where(folder => !folder.GetAllParents().Skip(1).Any(candidates.Contains)).ToHashSet();
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = file.Path;
                var folder = path.GetAllParents().FirstOrDefault(mods.Contains);
                if (folder == RelativePath.Empty || path.GetAllParents().Any(known.Contains)) continue;
                var target = cet.Join(folder.FileName).Join(path.RelativeTo(folder));
                if (!plan.TryAdd(target, file))
                    return ValueTask.FromResult<InstallerResult>(new NotSupported(Reason: "Ambiguous CET folder"));
            }
        }

        if (plan.Count == 0)
            return ValueTask.FromResult<InstallerResult>(new NotSupported(Reason: "Archive contains no recognized files"));

        foreach (var (relativePath, file) in plan)
        {
            _ = new LoadoutFile.New(tx, out var id)
            {
                LoadoutItemWithTargetPath = new LoadoutItemWithTargetPath.New(tx, id)
                {
                    TargetPath = (loadout.Id, LocationId.Game, relativePath),
                    LoadoutItem = new LoadoutItem.New(tx, id)
                    {
                        Name = relativePath.Name,
                        LoadoutId = loadout.Id,
                        ParentId = loadoutGroup.Id,
                    },
                },
                Hash = file.LibraryFile.Value.Hash,
                Size = file.LibraryFile.Value.Size,
            };
        }
        return ValueTask.FromResult<InstallerResult>(new Success());
    }
}
