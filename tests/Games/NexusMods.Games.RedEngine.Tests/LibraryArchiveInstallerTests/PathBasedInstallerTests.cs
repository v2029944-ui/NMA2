using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Games.RedEngine.ModInstallers;
using NexusMods.Games.TestFramework;
using NexusMods.Hashing.xxHash3;
using NexusMods.Paths;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;
using Xunit.DependencyInjection;

namespace NexusMods.Games.RedEngine.Tests.LibraryArchiveInstallerTests;

public class PathBasedInstallerTests(ITestOutputHelper outputHelper) : ALibraryArchiveInstallerTests<PathBasedInstallerTests, Cyberpunk2077Game>(outputHelper)
{
    protected override IServiceCollection AddServices(IServiceCollection services)
    {
        return base.AddServices(services)
            .AddRedEngineGames()
            .AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.6.1"));
    }

    /// <summary>
    /// Test cases, key is the name, the values are the archive file paths.
    /// </summary>
    public static readonly List<(string TestName, Type InstallerType, string[] Paths)> TestCases = new()
    {
        ( "Files Under No Folder", typeof(SimpleOverlayModInstaller), ["bin/x64/foo.exe", "archive/pc/mod/foo.archive"] ),
        ( "Files Under Sub Folders", typeof(SimpleOverlayModInstaller), ["mymod/bin/x64/foo.exe", "mymod/archive/pc/mod/foo.archive"] ),
        ( "All Common Prefixes", typeof(SimpleOverlayModInstaller), ["bin/x64/foo.exe", "engine/foo.exe", "r6/foo.exe", "red4ext/foo.exe", "archive/pc/mod/foo.archive"] ),
        ( "Files with no folder", typeof(FolderlessModInstaller), ["folder/filea.archive", "fileb.archive"] ),
        ( "Ignored Extensions", typeof(FolderlessModInstaller), ["folder/filea.archive", "file.txt", "docs/file.md", "bin/x64/file.pdf", "bin/x64/file.png"] ),
        ( "Appearance Preset", typeof(AppearancePresetInstaller), ["cool_choom.preset"] ),
    };

    public static IEnumerable<object[]> TestCaseData()
    {
        foreach (var row in TestCases)
        {
            yield return [row.TestName, row.InstallerType, row.Paths];
        }
    }

    
    [Theory]
    [MethodData(nameof(TestCaseData))]
    public async Task MapsPaths(string example, Type installerType, string[] archivePaths)
    {
        var loadout = await CreateLoadout();
        var archive = await AddFromPaths(archivePaths);
        var group = await Install(installerType, loadout, archive);

        await VerifyChildren(ChildrenFilesAndHashes(group), archivePaths).UseParameters(example);
    }

    [Fact]
    public async Task CetModFoldersKeepTheirScriptsAndDoNotRemapNormalGamePaths()
    {
        var profile = await CreateLoadout();
        const string root = "bin/x64/plugins/cyber_engine_tweaks/mods";
        var archive = await AddFromPaths([
            "pack/Ночь/init.lua", "pack/Ночь/lib/init.lua", "pack/Ночь/settings/config.json",
            "pack/День/init.lua", "pack/readme.txt", "pack/archive/pc/mod/extra.archive",
            $"pack/{root}/Lights/init.lua", $"pack/{root}/Lights/scripts/ui.lua",
        ]);
        var group = await Install(typeof(SimpleOverlayModInstaller), profile, archive);
        ChildrenFilesAndHashes(group).Select(row => row.Item3.Path.ToString()).Should().BeEquivalentTo(
            $"{root}/Ночь/init.lua", $"{root}/Ночь/lib/init.lua", $"{root}/Ночь/settings/config.json",
            $"{root}/День/init.lua", "archive/pc/mod/extra.archive", $"{root}/Lights/init.lua", $"{root}/Lights/scripts/ui.lua");
    }

    [Fact]
    public async Task StandaloneCetModWithoutRegularRoots()
    {
        var profile = await CreateLoadout();
        var archive = await AddFromPaths(["Луна/init.lua", "Луна/config.json", "notes.md"]);
        var group = await Install(typeof(SimpleOverlayModInstaller), profile, archive);
        const string root = "bin/x64/plugins/cyber_engine_tweaks/mods/Луна";
        ChildrenFilesAndHashes(group).Select(row => row.Item3.Path.ToString()).Should().BeEquivalentTo(
            $"{root}/init.lua", $"{root}/config.json");
    }

    [Fact]
    public async Task UnnamedInitFileIsNeverInstalledAsAnEntireGameFolder()
    {
        var profile = await CreateLoadout();
        var archive = await AddFromPaths(["init.lua", "random.txt", "archive/pc/mod/extra.archive"]);
        var group = await Install(typeof(SimpleOverlayModInstaller), profile, archive);
        ChildrenFilesAndHashes(group).Should().ContainSingle().Which.Item3.Path.ToString().Should().Be("archive/pc/mod/extra.archive");
    }

    private SettingsTask VerifyChildren(IEnumerable<(RelativePath FromPath, Hash Hash, Sdk.Games.GamePath GamePath)> childrenFilesAndHashes, string[] archivePaths, [CallerFilePath] string sourceFile = "")
    {
        var asArray = childrenFilesAndHashes.ToArray();
        
        return Verify(asArray.Select(row =>
                new
                {
                    FromPath = row.FromPath.ToString(),
                    Hash = row.Hash.ToString(),
                    ToGamePath = row.GamePath.ToString(),
                }
            // ReSharper disable once ExplicitCallerInfoArgument
        ), sourceFile: sourceFile);
    }
}
