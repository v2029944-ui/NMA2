using NexusMods.Sdk.Localization;
using System.Text.RegularExpressions;

using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Games.RedEngine.Cyberpunk2077.Emitters;

public static partial class PatternDefinitions
{
    public static readonly Pattern[] Definitions =
    [
        new Pattern
        {
            DependencyName = "Codeware",
            DependencyPaths =
            [
                new GamePath(LocationId.Game, "red4ext/plugins/CodeWare/CodeWare.dll"),
            ],
            ModId = ModId.From(7780),
            DependantSearchPatterns =
            [
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, ""),
                    Extension = new Extension(".reds"),
                    Regex = ExtendsScriptableService(),
                },
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, ""),
                    Extension = new Extension(".lua"),
                    Regex = CodewareRegex(),
                },
            ],
            ExplanationFactory = static () => UiText.PatternCodeware,
        },
        new Pattern
        {
            DependencyName = "Virtual Atelier",
            DependencyPaths =
            [
                new GamePath(LocationId.Game, "archive/pc/mod/VirtualAtelier.archive"),
                new GamePath(LocationId.Game, "archive/pc/mod/VirtualAtelier.archive.xl"),
                new GamePath(LocationId.Game, "r6/scripts/virtual-atelier-full/core/Events.reds"),
            ],
            ModId = ModId.From(2987),
            DependantSearchPatterns =
            [
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, "r6/scripts"),
                    Extension = new Extension(".reds"),
                    Regex = VirtualShopRegistrationMatcher(), 
                },
            ],
            ExplanationFactory = static () => UiText.PatternVirtualAtelier,
        },
        new Pattern
        {
            DependencyName = "Appearance Menu Mod (AMM)",
            DependencyPaths =
            [
                new GamePath(LocationId.Game, "bin/x64/plugins/cyber_engine_tweaks/mods/AppearanceMenuMod/init.lua"),
            ],
            ModId = ModId.From(790),
            DependantSearchPatterns = [
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, "bin/x64/plugins/cyber_engine_tweaks/mods/AppearanceMenuMod/Collabs"),
                    Extension = new Extension(".lua"),
                },
            ],
            ExplanationFactory = static () => UiText.PatternAMM,
        },
        new Pattern
        {
            DependencyName = "Red4Ext",
            DependencyPaths =
            [
                new GamePath(LocationId.Game, "bin/x64/winmm.dll"),
                new GamePath(LocationId.Game, "red4ext/RED4ext.dll"),
            ],
            ModId = ModId.From(2380),
            DependantSearchPatterns = 
            [
                new DependantSearchPattern {
                    Path = new GamePath(LocationId.Game, "red4ext/plugins"),
                    Extension = new Extension(".dll"),
                },
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, "r6"),
                    Extension = new Extension(".reds"),
                },
            ],
            ExplanationFactory = static () => UiText.PatternRed4Ext,
        },
        new Pattern
        {
            DependencyName = "TweakXL",
            DependencyPaths =
            [
                new GamePath(LocationId.Game, "red4ext/plugins/TweakXL/TweakXL.dll"),
            ],
            ModId = ModId.From(4197),
            DependantSearchPatterns = [
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, "r6/tweaks"),
                    Extension = new Extension(".tweak"),
                },
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, "r6/tweaks"),
                    Extension = new Extension(".yml"),
                },
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, "r6/tweaks"),
                    Extension = new Extension(".yaml"),
                },
            ],
            ExplanationFactory = static () => UiText.PatternTweakXL,
        },
        new Pattern
        {
            DependencyName = "ArchiveXL",
            DependencyPaths =
            [
                new GamePath(LocationId.Game, "red4ext/plugins/ArchiveXL/ArchiveXL.dll"),
            ],
            ModId = ModId.From(4198),
            DependantSearchPatterns = [
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, "mods"),
                    Extension = new Extension(".xl"),
                },
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, "archive"),
                    Extension = new Extension(".xl"),
                }
            ],
            ExplanationFactory = static () => UiText.PatternArchiveXL,
        },
        new Pattern
        {
            DependencyName = "Cyber Engine Tweaks (CET)",
            DependencyPaths =
            [
                new GamePath(LocationId.Game, "bin/x64/version.dll"),
            ],
            ModId = ModId.From(107),
            DependantSearchPatterns = [
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, "bin/x64/plugins/cyber_engine_tweaks"),
                    Extension = new Extension(".lua"),
                },
            ],
            ExplanationFactory = static () => UiText.PatternCET,
        },
        new Pattern
        {
            DependencyName = "Appearance Change Unlocker",
            DependencyPaths =
            [
                new GamePath(LocationId.Game, "bin/x64/plugins/cyber_engine_tweaks/mods/AppearanceChangeUnlocker/init.lua"),
            ],
            ModId = ModId.From(3850),
            DependantSearchPatterns = [
                new DependantSearchPattern
                {
                    Path = new GamePath(LocationId.Game, "bin/x64/plugins/cyber_engine_tweaks/mods/AppearanceChangeUnlocker/character-preset"),
                    Extension = new Extension(".preset"),
                },
            ],
            ExplanationFactory = static () => UiText.PatternACU,
        },
    ];

#region GeneratedRegexes
    
    [GeneratedRegex(@"extends\s+ScriptableService\s+{")]
    private static partial Regex ExtendsScriptableService();
    
    [GeneratedRegex(@"\s+Codeware\s+")]
    private static partial Regex CodewareRegex();
    
    [GeneratedRegex("ref<VirtualShopRegistration>")]
    private static partial Regex VirtualShopRegistrationMatcher();
    
#endregion

}
