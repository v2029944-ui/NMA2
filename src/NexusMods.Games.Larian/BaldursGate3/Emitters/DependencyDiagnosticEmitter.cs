using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Abstractions.Diagnostics.Emitters;
using NexusMods.Abstractions.Diagnostics.References;
using NexusMods.Abstractions.Diagnostics.Values;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Games.Generic;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Games.Larian.BaldursGate3.Utils.LsxXmlParsing;
using NexusMods.Hashing.xxHash3;
using NexusMods.Games.Larian.BaldursGate3.Utils.PakParsing;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.NexusModsApi;
using Polly;
using NexusMods.Sdk.Resources;

namespace NexusMods.Games.Larian.BaldursGate3.Emitters;

public class DependencyDiagnosticEmitter : ILoadoutDiagnosticEmitter
{
    private readonly ILogger _logger;
    private readonly IResourceLoader<Hash, Outcome<LspkPackageFormat.PakMetaData>> _metadataPipeline;
    private readonly IOSInformation _os;
    private readonly GameDomain _gameDomain;

    public DependencyDiagnosticEmitter(IServiceProvider serviceProvider, ILogger<DependencyDiagnosticEmitter> logger, IOSInformation os, IGameDomainToGameIdMappingCache mappingCache)
    {
        _logger = logger;
        _metadataPipeline = Pipelines.GetMetadataPipeline(serviceProvider);
        _os = os;
        _gameDomain = mappingCache[BaldursGate3.NexusModsGameId.Value];
    }

    public async IAsyncEnumerable<Diagnostic> Diagnose(Loadout.ReadOnly loadout, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var tree = await loadout.InstallationInstance.GetGame().Synchronizer.BuildSyncTree(loadout);
        await foreach (var diagnostic in Diagnose(loadout, tree.ToFrozenDictionary(), cancellationToken))
            yield return diagnostic;
    }

    public async IAsyncEnumerable<Diagnostic> Diagnose(Loadout.ReadOnly loadout, FrozenDictionary<GamePath, SyncNode> tree,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var hasExtender = tree.TryGetValue(Bg3Constants.BG3SEGamePath, out var extender) && extender.HaveLoadout;
        var packages = tree.Where(pair => ModSettingsFile.IsPak(pair.Key) && pair.Value.Loadout.HaveEntityId)
            .Select(pair => LoadoutFile.Load(loadout.Db, pair.Value.Loadout.EntityId)).ToArray();

        // BG3SE WINEDLLOVERRIDE diagnostic
        if (_os.IsLinux && hasExtender && loadout.Installation.Store == GameStore.Steam)
        {
            // yield return Diagnostics.
            yield return Diagnostics.CreateBg3SeWineDllOverrideSteam(Template: "text");
        }

        var diagnostics = await DiagnosePakModulesAsync(loadout, packages, hasExtender, cancellationToken);
        foreach (var diagnostic in diagnostics)
        {
            yield return diagnostic;
        }
    }

#region Diagnosers

    private async Task<IEnumerable<Diagnostic>> DiagnosePakModulesAsync(Loadout.ReadOnly loadout,
        LoadoutFile.ReadOnly[] pakLoadoutFiles, bool hasExtender, CancellationToken cancellationToken)
    {
        var metaFileTuples = await GetAllPakMetadata(pakLoadoutFiles,
                _metadataPipeline,
                _logger,
                cancellationToken
            )
            .ToArrayAsync(cancellationToken: cancellationToken);

        var diagnostics = new List<Diagnostic>();
        var modules = metaFileTuples.Where(t => t.Item2.Exception == null && !t.Item2.Result.IsOverride)
            .Select(t => t.Item2.Result.MetaFileData).ToArray();
        try
        {
            if (modules.All(m => !string.IsNullOrWhiteSpace(m.ModuleShortDesc.Uuid)))
                ModuleOrder.Resolve(modules, m => m.ModuleShortDesc.Uuid, m => m.Dependencies.Select(dep => dep.Uuid));
        }
        catch (InvalidDataException ex) { diagnostics.Add(ModuleDiagnostics.Invalid(ex.Message)); }

        foreach (var metaFileTuple in metaFileTuples)
        {
            var (mod, metadataOrError) = metaFileTuple;
            var loadoutItemGroup = mod.AsLoadoutItemWithTargetPath().AsLoadoutItem().Parent;

            // error case
            if (metadataOrError.Exception is null && metadataOrError.Result.IsOverride) continue;
            if (metadataOrError.Exception is not null ||
                !Guid.TryParse(metadataOrError.Result.MetaFileData.ModuleShortDesc.Uuid, out var id) || id == Guid.Empty ||
                string.IsNullOrWhiteSpace(metadataOrError.Result.MetaFileData.ModuleShortDesc.Folder))
            {
                diagnostics.Add(Diagnostics.CreateInvalidPakFile(
                        ModName: loadoutItemGroup.ToReference(loadout),
                        PakFileName: mod.AsLoadoutItemWithTargetPath().TargetPath.Item3.FileName
                    )
                );
                continue;
            }

            // non error case
            var pakMetaData = metadataOrError.Result;

            // check if the mod requires the script extender and if SE is missing
            if (pakMetaData.ScriptExtenderConfigMetadata is { HasValue: true, Value.RequiresScriptExtender: true } &&
                !hasExtender)
            {
                diagnostics.Add(Diagnostics.CreateMissingRequiredScriptExtender(
                    ModName: loadoutItemGroup.ToReference(loadout),
                    PakName:pakMetaData.MetaFileData.ModuleShortDesc.Name,
                    BG3SENexusLink:BG3SENexusModsLink));
            }

            // check dependencies
            var dependencies = pakMetaData.MetaFileData.Dependencies;
            foreach (var dependency in dependencies)
            {
                var dependencyUuid = dependency.Uuid;
                if (dependencyUuid == string.Empty)
                    continue;

                var matchingDeps = metaFileTuples.Where(
                        x =>
                            x.Item2.Exception is null &&
                            !x.Item2.Result.IsOverride && string.Equals(x.Item2.Result.MetaFileData.ModuleShortDesc.Uuid, dependencyUuid, StringComparison.OrdinalIgnoreCase)
                    )
                    .ToArray();

                if (matchingDeps.Length == 0)
                {
                    // Missing dependency
                    diagnostics.Add(Diagnostics.CreateMissingDependency(
                            ModName: loadoutItemGroup.ToReference(loadout),
                            MissingDepName: dependency.Name,
                            MissingDepVersion: dependency.SemanticVersion.ToString(),
                            PakModuleName: pakMetaData.MetaFileData.ModuleShortDesc.Name,
                            PakModuleVersion: pakMetaData.MetaFileData.ModuleShortDesc.SemanticVersion.ToString(),
                            NexusModsLink: NexusModsLink
                        )
                    );
                    continue;
                }

                if (dependency.SemanticVersion == default(LsxXmlFormat.ModuleVersion))
                    continue;

                var highestInstalledMatch = matchingDeps.MaxBy(
                    x => x.Item2.Result.MetaFileData.ModuleShortDesc.SemanticVersion
                );
                var installedMatchModule = highestInstalledMatch.Item2.Result.MetaFileData.ModuleShortDesc;
                var matchLoadoutItemGroup = highestInstalledMatch.Item1.AsLoadoutItemWithTargetPath().AsLoadoutItem().Parent;

                // Check if found dependency is outdated
                if (installedMatchModule.SemanticVersion < dependency.SemanticVersion)
                {
                    diagnostics.Add(Diagnostics.CreateOutdatedDependency(
                            ModName: loadoutItemGroup.ToReference(loadout),
                            PakModuleName: pakMetaData.MetaFileData.ModuleShortDesc.Name,
                            PakModuleVersion: pakMetaData.MetaFileData.ModuleShortDesc.SemanticVersion.ToString(),
                            DepModName: matchLoadoutItemGroup.ToReference(loadout),
                            DepName: installedMatchModule.Name,
                            MinDepVersion: dependency.SemanticVersion.ToString(),
                            CurrentDepVersion: installedMatchModule.SemanticVersion.ToString()
                        )
                    );
                }
            }
        }

        return diagnostics;
    }

#endregion Diagnosers

#region Helpers

    private static async IAsyncEnumerable<ValueTuple<LoadoutFile.ReadOnly, Outcome<LspkPackageFormat.PakMetaData>>> GetAllPakMetadata(
        LoadoutFile.ReadOnly[] pakLoadoutFiles,
        IResourceLoader<Hash, Outcome<LspkPackageFormat.PakMetaData>> metadataPipeline,
        ILogger logger,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var pakLoadoutFile in pakLoadoutFiles)
        {
            Outcome<LspkPackageFormat.PakMetaData> outcome;
            try
            {
                outcome = (await metadataPipeline.LoadResourceAsync(pakLoadoutFile.Hash, cancellationToken)).Data;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                outcome = Outcome.FromException<LspkPackageFormat.PakMetaData>(e);
            }

            if (outcome.Exception is not null)
            {
                logger.LogWarning(outcome.Exception, "Detected invalid BG3 Pak file: `{Name}`", pakLoadoutFile.AsLoadoutItemWithTargetPath().TargetPath.Item3);
            }

            yield return (pakLoadoutFile, outcome);
        }
    }

    private NamedLink NexusModsLink => new("Nexus Mods - Baldur's Gate 3", NexusModsUrlBuilder.GetGameUri(_gameDomain));
    private NamedLink BG3SENexusModsLink => new("Nexus Mods", NexusModsUrlBuilder.GetModUri(_gameDomain, ModId.From(2172)));

#endregion Helpers
}
