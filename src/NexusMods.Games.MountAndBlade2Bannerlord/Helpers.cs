using System.Runtime.CompilerServices;
using System.Xml;
using Bannerlord.LauncherManager.Utils;
using NexusMods.Abstractions.Loadouts.Extensions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Localization;
using Bannerlord.ModuleManager;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Games.Generic;
using NexusMods.Games.MountAndBlade2Bannerlord.Models;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Resources;

namespace NexusMods.Games.MountAndBlade2Bannerlord;

public static class Helpers
{
    public static async IAsyncEnumerable<ValueTuple<BannerlordModuleLoadoutItem.ReadOnly, ModuleInfoExtended>> GetAllManifestsAsync(
        ILogger logger,
        Loadout.ReadOnly loadout,
        IResourceLoader<BannerlordModuleLoadoutItem.ReadOnly, ModuleInfoExtended> pipeline,
        [EnumeratorCancellation] CancellationToken cancellationToken, bool requireValid = false)
    {
        var enumerable = LoadoutItem.FindByLoadout(loadout.Db, loadout)
            .OfTypeLoadoutItemGroup()
            .OfTypeBannerlordModuleLoadoutItem();

        foreach (var bannerlordMod in enumerable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!bannerlordMod.AsLoadoutItemGroup().AsLoadoutItem().IsEnabled()) continue;
            Resource<ModuleInfoExtended> resource;

            try
            {
                resource = await pipeline.LoadResourceAsync(bannerlordMod, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Exception while getting manifest for `{Name}`", bannerlordMod.AsLoadoutItemGroup().AsLoadoutItem().Name);
                if (requireValid) throw new InvalidDataException(UiText.BannerlordInvalidManifest, e);
                continue;
            }

            yield return (bannerlordMod, resource.Data);
        }
    }

    internal static ModuleInfoExtended ReadModule(Stream stream)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = 8 * 1024 * 1024,
        });
        var document = new XmlDocument { XmlResolver = null };
        ModuleInfoExtended module;
        try
        {
            document.Load(reader);
            if (document.DocumentElement?.Name != "Module") throw new InvalidDataException(UiText.BannerlordInvalidManifest);
            module = ModuleInfoExtended.FromXml(document);
        }
        catch (Exception ex) when (ex is XmlException or FormatException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException(UiText.BannerlordInvalidManifest, ex);
        }
        if (string.IsNullOrWhiteSpace(module.Id) || module.Id.IndexOfAny(['*', '\r', '\n', '/', '\\', '"']) >= 0 ||
            string.IsNullOrWhiteSpace(module.Name) || module.Id is "." or "..")
            throw new InvalidDataException(UiText.BannerlordInvalidManifest);
        return module;
    }

    internal static bool SinglePlayer(ModuleInfoExtended module) =>
        module.IsSingleplayerModule || (!module.IsMultiplayerModule && !module.IsServerModule);

    // Read from this installation on every launch. Game updates and optional DLC can
    // change the available modules and their versions without changing the profile.
    public static IReadOnlyList<ModuleInfoExtended> InstalledGameModules(GameInstallation game, ILogger log,
        CancellationToken cancellationToken)
    {
        var root = game.Locations[LocationId.Game].Path / BannerlordConstants.ModsFolder;
        if (!root.DirectoryExists()) return [];
        var modules = new List<ModuleInfoExtended>();
        foreach (var directory in root.EnumerateDirectories("*", recursive: false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = directory / BannerlordConstants.SubModuleFile;
            if (!file.FileExists) continue;
            try
            {
                using var stream = file.Read();
                var module = ReadModule(stream);
                if (module.IsOfficial && SinglePlayer(module)) modules.Add(module);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Cannot read installed Bannerlord manifest {Path}", file);
            }
        }
        return modules.OrderByDescending(m => m.Id == "Native").ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static async Task<string[]> SinglePlayerLoadOrderAsync(IServiceProvider services, ILogger log,
        Loadout.ReadOnly loadout, CancellationToken cancellationToken)
    {
        var installed = InstalledGameModules(loadout.InstallationInstance, log, cancellationToken);
        if (!installed.Any(m => m.Id.Equals("Native", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(UiText.MissingBannerlordModules);

        var enabled = new List<ModuleInfoExtended>(installed);
        await foreach (var (_, module) in GetAllManifestsAsync(log, loadout, Pipelines.GetManifestPipeline(services), cancellationToken, requireValid: true))
        {
            if (SinglePlayer(module))
                enabled.Add(module);
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var module in enabled)
            if (!names.Add(module.Id)) throw new InvalidDataException(string.Format(UiText.DuplicateModule, module.Id));
        foreach (var module in enabled)
        foreach (var requirement in module.DependentModules)
            if (!requirement.IsOptional && !names.Contains(requirement.Id))
                throw new InvalidDataException(string.Format(UiText.RequiredPlugin, module.Name, requirement.Id));

        // Validate hard dependencies before asking the launcher to apply its additional ordering rules.
        var ordered = ModuleOrder.Resolve(enabled, m => m.Id,
            m => m.DependentModules.Where(d => !d.IsOptional).Select(d => d.Id));
        var sorted = SortHelper.AutoSort(ordered).Select(module => module.Id).ToArray();
        if (sorted.Length != enabled.Count || !names.SetEquals(sorted))
            throw new InvalidDataException(string.Format(UiText.ModuleCycle, string.Join(", ", names)));
        return sorted;
    }
}
