using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using Mutagen.Bethesda.Plugins;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Abstractions.Diagnostics.Emitters;
using NexusMods.Abstractions.Diagnostics.References;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Extensions;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Games.CreationEngine.Abstractions;
using NexusMods.Games.Generic;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Games.CreationEngine.Emitters;

public sealed class MissingMasterEmitter(ICreationEngineGame game) : ILoadoutDiagnosticEmitter
{
    public async IAsyncEnumerable<Diagnostic> Diagnose(Loadout.ReadOnly loadout,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tree = await game.Synchronizer.BuildSyncTree(loadout);
        await foreach (var issue in Diagnose(loadout, tree.ToFrozenDictionary(), cancellationToken))
            yield return issue;
    }

    public async IAsyncEnumerable<Diagnostic> Diagnose(Loadout.ReadOnly loadout,
        FrozenDictionary<GamePath, SyncNode> syncTree, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var disabled = new Dictionary<string, LoadoutItemGroup.ReadOnly>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in LoadoutItem.FindByLoadout(loadout.Db, loadout).OfTypeLoadoutItemWithTargetPath())
        {
            GamePath path = item.TargetPath;
            if (PluginsFile.IsPlugin(path) && !item.AsLoadoutItem().IsEnabled())
                disabled[path.Path.FileName.ToString()] = item.AsLoadoutItem().Parent;
        }

        HashSet<string>? external = null;
        var entries = new List<PluginsFile.Entry>();
        foreach (var (path, node) in syncTree)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!node.HaveLoadout || !node.Loadout.HaveEntityId || !PluginsFile.IsPlugin(path)) continue;
            PluginsFile.Entry? entry = null;
            Diagnostic? error = null;
            try { entry = await PluginsFile.Read(game, loadout, path, node.Loadout); }
            catch (InvalidDataException ex) { error = ModuleDiagnostics.Invalid(ex.Message); }
            if (error != null) yield return error;
            if (entry == null) continue;

            entries.Add(entry);
            var group = LoadoutItem.Load(loadout.Db, node.Loadout.EntityId).Parent.ToReference(loadout);
            var plugin = ModKey.FromFileName(entry.Name);
            foreach (var name in entry.Requires)
            {
                if (syncTree.TryGetValue(KnownPaths.Data / name, out var found) && found.HaveLoadout)
                {
                    if (found.Loadout.HaveEntityId) continue;
                    external ??= await PluginsFile.ActiveExternalPlugins(game, loadout, cancellationToken);
                    if (external.Contains(name)) continue;
                    yield return ModuleDiagnostics.Invalid(string.Format(NexusMods.Sdk.Localization.UiText.RequiredPlugin, entry.Name, name));
                    continue;
                }
                var master = ModKey.FromFileName(name);
                yield return disabled.TryGetValue(name, out var missing)
                    ? Diagnostics.CreateMissingMasterIsDisabled(group, plugin, master, missing.ToReference(loadout))
                    : Diagnostics.CreateMissingMaster(group, plugin, master);
            }
        }

        Diagnostic? cycle = null;
        try { ModuleOrder.Resolve(entries, e => e.Name, e => e.Requires); }
        catch (InvalidDataException ex) { cycle = ModuleDiagnostics.Invalid(ex.Message); }
        if (cycle != null) yield return cycle;
    }
}
