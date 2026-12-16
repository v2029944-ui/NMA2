using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Files.Diff;
using NexusMods.App.UI.Controls.Trees;
using NexusMods.App.UI.Workbench;
using NexusMods.Games.CreationEngine.Emitters;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using Fallout = NexusMods.Games.CreationEngine.Fallout4.Fallout4;
using Skyrim = NexusMods.Games.CreationEngine.SkyrimSE.SkyrimSE;

namespace NexusMods.UI.Tests;

public sealed partial class GameSupportTests
{
    private static async Task<DiskDiffEntry> Preview(Loadout.ReadOnly loadout, GamePath path)
    {
        var sync = loadout.InstallationInstance.GetGame().Synchronizer;
        var state = await sync.ReindexState(loadout.InstallationInstance);
        var preview = await sync.LoadoutToDiskDiffAsync(loadout, sync.GetPreviouslyAppliedDiskState(state), sync.GetDiskStateForGame(state));
        return preview[path].Item.Value;
    }

    private static async Task<LoadoutItemGroup.ReadOnly> Install(IServiceProvider service, LoadoutId profile,
        params (string Path, byte[] Contents)[] files)
    {
        var directory = Directory.CreateTempSubdirectory("NMA2 мод ");
        try
        {
            var file = Path.Combine(directory.FullName, $"Test-{Guid.NewGuid():N}.zip");
            using (var archive = ZipFile.Open(file, ZipArchiveMode.Create))
            {
                foreach (var (name, data) in files)
                {
                    using var entry = archive.CreateEntry(name).Open();
                    entry.Write(data);
                }
            }
            var mod = (await new VersionCatalog(service).AddArchivesAsync([file], default)).Single();
            var item = LibraryItem.Load(service.GetRequiredService<IConnection>().Db, mod.Id);
            var result = await service.GetRequiredService<ILoadoutManager>().InstallItem(item, profile);
            result.LoadoutItemGroup.Should().NotBeNull();
            return result.LoadoutItemGroup!.Value;
        }
        finally { directory.Delete(recursive: true); }
    }

    private static async Task Disable(IServiceProvider service, LoadoutItemGroup.ReadOnly group)
    {
        using var tx = service.GetRequiredService<IConnection>().BeginTransaction();
        tx.Add(group.Id, LoadoutItem.Disabled, Null.Instance);
        await tx.Commit();
    }

    // Minimal TES4 header with a HEDR and optional MAST/DATA pairs. No game assets needed.
    private static byte[] Plugin(bool fallout, bool master, params string[] requires)
    {
        using var output = new MemoryStream();
        using var w = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        w.Write("TES4"u8);
        w.Write(0);
        w.Write(master ? 1 : 0);
        w.Write(0L);
        w.Write((ushort)(fallout ? 131 : 44));
        w.Write((ushort)0);
        w.Write("HEDR"u8);
        w.Write((ushort)12);
        w.Write(fallout ? 1.0f : 1.7f);
        w.Write(0);
        w.Write(2048);
        foreach (var dependency in requires)
        {
            w.Write("MAST"u8);
            w.Write((ushort)(dependency.Length + 1));
            w.Write(Encoding.ASCII.GetBytes(dependency));
            w.Write((byte)0);
            w.Write("DATA"u8);
            w.Write((ushort)8);
            w.Write(0L);
        }
        w.Seek(4, SeekOrigin.Begin);
        w.Write((int)output.Length - 24);
        return output.ToArray();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreationEngineAppliesMastersThenDependantsAndRestoresUserFiles(bool fallout)
    {
        await using var service = Open();
        var installation = fallout ? Find<Fallout>(service) : Find<Skyrim>(service);
        await Seed(installation, fallout ? "Fallout4.exe" : "SkyrimSE.exe");
        var main = fallout ? "Fallout4.esm" : "Skyrim.esm";
        await Seed(installation, "Data/" + main);
        var plugins = installation.Locations[LocationId.AppData].Path / "plugins.txt";
        plugins.Parent.CreateDirectory();
        var original = "# Existing list\r\n*External.esp\r\nOther.esp\r\n";
        await plugins.WriteAllTextAsync(original);
        var save = installation.Locations[LocationId.Preferences].Path.Combine("Saves/player.sav");
        save.Parent.CreateDirectory();
        await save.WriteAllTextAsync("do not touch");
        var manager = service.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(installation, "Тест плагинов");
        var sync = installation.GetGame().Synchronizer;
        var emitter = installation.GetGame().DiagnosticEmitters.OfType<MissingMasterEmitter>().Single();
        var patch = await Install(service, profile.LoadoutId, ("Wrapper/data/Patch.esp", Plugin(fallout, false, "base.ESM", main)));
        (await emitter.Diagnose(profile.Rebase(), default).ToArrayAsync()).Should().ContainSingle();
        var apply = async () => await sync.Synchronize(profile.Rebase());
        await FluentActions.Awaiting(apply).Should().ThrowAsync<InvalidDataException>();
        (await plugins.ReadAllTextAsync()).Should().Be(original);
        var pluginPath = installation.Locations[LocationId.Game].Path.Combine("Data/Patch.esp");
        pluginPath.FileExists.Should().BeFalse();
        var master = await Install(service, profile.LoadoutId, ("Data/Base.esm", Plugin(fallout, true, main)));
        (await emitter.Diagnose(profile.Rebase(), default).ToArrayAsync()).Should().BeEmpty();
        var configPath = new GamePath(LocationId.AppData, "plugins.txt");
        var preview = await Preview(profile.Rebase(), configPath);
        preview.ChangeType.Should().Be(FileChangeType.Modified);
        (await plugins.ReadAllTextAsync()).Should().Be(original);
        pluginPath.FileExists.Should().BeFalse();
        await apply();
        pluginPath.FileExists.Should().BeTrue();
        var actual = await Preview(profile.Rebase(), configPath);
        actual.ChangeType.Should().Be(FileChangeType.None);
        actual.Hash.Should().Be(preview.Hash);
        actual.Size.Should().Be(preview.Size);
        var text = await plugins.ReadAllTextAsync();
        text.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Should().ContainInOrder("# Existing list", "*External.esp", "Other.esp", "*Base.esm", "*Patch.esp");
        text.Should().NotContain("*" + main);
        var applied = profile.Rebase();
        sync.ShouldSynchronize(applied, sync.GetPreviouslyAppliedDiskState(applied.Installation),
            sync.GetDiskStateForGame(applied.Installation)).Should().BeFalse();
        await apply();
        (await plugins.ReadAllTextAsync()).Should().Be(text);
        await Disable(service, master);
        (await emitter.Diagnose(profile.Rebase(), default).ToArrayAsync()).Should().ContainSingle();
        await Disable(service, patch);
        await apply();
        pluginPath.FileExists.Should().BeFalse();
        (await plugins.ReadAllTextAsync()).Should().Be(original);
        await manager.DeactivateCurrentLoadout(installation);
        (await plugins.ReadAllTextAsync()).Should().Be(original);
        (await save.ReadAllTextAsync()).Should().Be("do not touch");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreationEnginePlacesExtendersAndWrappedAssetsCorrectly(bool fallout)
    {
        await using var service = Open();
        var game = fallout ? Find<Fallout>(service) : Find<Skyrim>(service);
        await Seed(game, fallout ? "Fallout4.exe" : "SkyrimSE.exe");
        var ini = game.Locations[LocationId.Preferences].Path / "Fallout4Custom.ini";
        const string user = "[General]\r\nsLanguage=ru\r\n[Archive]\r\nbInvalidateOlderFiles=0\r\n; user note\r\n[Display]\r\nfTest=1\r\n";
        if (fallout)
        {
            ini.Parent.CreateDirectory();
            await ini.WriteAllTextAsync(user);
        }
        var manager = service.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Расширитель скриптов");
        var loader = fallout ? "f4se_loader.exe" : "skse64_loader.exe";
        var plugin = fallout ? "F4SE/Plugins/Example.dll" : "SKSE/Plugins/Example.dll";
        var archive = fallout ? "Assets.ba2" : "Assets.bsa";
        var group = await Install(service, profile.LoadoutId,
            ("README.txt", "documentation"u8.ToArray()),
            ("Release/Mod/" + loader, "loader"u8.ToArray()),
            ("Release/Mod/dAtA/" + plugin, "plugin"u8.ToArray()),
            ("Release/Mod/data/Textures/clouds.dds", "cloud"u8.ToArray()),
            ("Release/Mod/Data/" + archive, "example"u8.ToArray()));
        var root = game.Locations[LocationId.Game].Path;
        var sync = game.GetGame().Synchronizer;
        var diff = await service.GetRequiredService<ISynchronizerService>().GetApplyDiffTreeAsync(profile.LoadoutId);
        var (nodes, _) = DiffTreeViewModel.BuildPreview(diff, game);
        var textures = nodes[new GamePath(LocationId.Game, "Data/Textures")];
        textures.FileSize.Should().Be(5);
        textures.FileCount.Should().Be(1);
        textures.ChangeType.Should().Be(FileChangeType.Added);
        nodes[new GamePath(LocationId.Game, "Data")].FileSize.Should().Be(18);
        var destination = nodes[new GamePath(LocationId.Game, "")];
        destination.Name.Should().Contain(game.Game.DisplayName).And.NotContain(root.ToString());
        destination.FullPath.Should().Be(root.ToString());
        if (fallout)
        {
            var preview = await Preview(profile.Rebase(), new GamePath(LocationId.Preferences, "Fallout4Custom.ini"));
            preview.OriginalSize.Should().Be(ini.FileInfo.Size);
            preview.Size.Should().NotBe(ini.FileInfo.Size);
            preview.ChangeType.Should().Be(FileChangeType.Modified);
            (await ini.ReadAllTextAsync()).Should().Be(user);
        }
        await sync.Synchronize(profile.Rebase());
        (root / loader).FileExists.Should().BeTrue();
        root.Combine("Data/" + plugin).FileExists.Should().BeTrue();
        root.Combine("Data/Textures/clouds.dds").FileExists.Should().BeTrue();
        root.Combine("Data/" + archive).FileExists.Should().BeTrue();
        root.Combine("Data/README.txt").FileExists.Should().BeFalse();
        if (fallout)
        {
            var active = await ini.ReadAllTextAsync();
            active.Should().Contain("bInvalidateOlderFiles=1").And.Contain("sResourceDataDirsFinal=\r\n").And.Contain("sLanguage=ru");
            await sync.Synchronize(profile.Rebase());
            (await ini.ReadAllTextAsync()).Should().Be(active);
            await ini.WriteAllTextAsync(active.Replace("fTest=1", "fTest=2"));
        }
        else ini.FileExists.Should().BeFalse();
        await Disable(service, group);
        await sync.Synchronize(profile.Rebase());
        if (fallout) (await ini.ReadAllTextAsync()).Should().Be(user.Replace("fTest=1", "fTest=2"));
        (root / loader).FileExists.Should().BeFalse();
        await manager.DeactivateCurrentLoadout(game);
        if (fallout) (await ini.ReadAllTextAsync()).Should().Be(user.Replace("fTest=1", "fTest=2"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreationEngineRejectsInvalidOrCyclicHeadersWithoutChangingTheGame(bool cycle)
    {
        await using var service = Open();
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Нерабочий мод");
        if (cycle)
            await Install(service, profile.LoadoutId, ("A.esp", Plugin(false, false, "B.esp")), ("B.esp", Plugin(false, false, "A.esp")));
        else await Install(service, profile.LoadoutId, ("A.esp", "not a plugin"u8.ToArray()));
        var emitter = game.GetGame().DiagnosticEmitters.OfType<MissingMasterEmitter>().Single();
        (await emitter.Diagnose(profile.Rebase(), default).ToArrayAsync()).Should().ContainSingle();
        await FluentActions.Awaiting(() => game.GetGame().Synchronizer.Synchronize(profile.Rebase()))
            .Should().ThrowAsync<InvalidDataException>();
        game.Locations[LocationId.Game].Path.Combine("Data/A.esp").FileExists.Should().BeFalse();
        game.Locations[LocationId.AppData].Path.Combine("plugins.txt").FileExists.Should().BeFalse();
    }

    [Fact]
    public async Task ProfileSwitchHonoursManualPluginEditsAndDoesNotLeakMods()
    {
        await using var service = Open();
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        var plugins = game.Locations[LocationId.AppData].Path / "plugins.txt";
        plugins.Parent.CreateDirectory();
        await plugins.WriteAllTextAsync("# old\r\n");
        var manager = service.GetRequiredService<ILoadoutManager>();
        var first = await manager.CreateLoadout(game, "Первый");
        var second = await manager.CreateLoadout(game, "Второй");
        await Install(service, first.LoadoutId, ("A.esp", Plugin(false, false)));
        await Install(service, second.LoadoutId, ("B.esp", Plugin(false, false)));
        var sync = game.GetGame().Synchronizer;
        await sync.Synchronize(first.Rebase());
        var config = await plugins.ReadAllTextAsync();
        config.Should().Contain("*A.esp").And.NotContain("*B.esp");
        await plugins.WriteAllTextAsync(config.Replace("# old", "# external\r\n*Manual.esp"));
        await sync.Synchronize(second.Rebase());
        (await plugins.ReadAllTextAsync()).Should().Contain("# external").And.Contain("*Manual.esp").And.Contain("*B.esp").And.NotContain("*A.esp");
        var data = game.Locations[LocationId.Game].Path / "Data";
        (data / "A.esp").FileExists.Should().BeFalse();
        (data / "B.esp").FileExists.Should().BeTrue();
        await sync.Synchronize(first.Rebase());
        (await plugins.ReadAllTextAsync()).Should().Contain("*Manual.esp").And.Contain("*A.esp").And.NotContain("*B.esp");
        await manager.DeactivateCurrentLoadout(game);
        (await plugins.ReadAllTextAsync()).Should().Be("# external\r\n*Manual.esp\r\n");
        (data / "A.esp").FileExists.Should().BeFalse();
        (data / "B.esp").FileExists.Should().BeFalse();
    }

    [Fact]
    public async Task ProfileRefusesToOverwriteSettingsEditedAfterScanning()
    {
        await using var service = Open();
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        var plugins = game.Locations[LocationId.AppData].Path / "plugins.txt";
        plugins.Parent.CreateDirectory();
        await plugins.WriteAllTextAsync("# original");
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Проверка");
        await Install(service, profile.LoadoutId, ("A.esp", Plugin(false, false)));
        var current = profile.Rebase();
        var sync = game.GetGame().Synchronizer;
        var tree = await sync.BuildSyncTree(current);
        sync.ProcessSyncTree(tree);
        await plugins.WriteAllTextAsync("# edited");
        await FluentActions.Awaiting(() => sync.RunActions(tree, current)).Should().ThrowAsync<IOException>();
        (await plugins.ReadAllTextAsync()).Should().Be("# edited");
        game.Locations[LocationId.Game].Path.Combine("Data/A.esp").FileExists.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalMasterMustBeActiveAndUserEncodingIsPreserved(bool fallout)
    {
        await using var service = Open();
        var game = fallout ? Find<Fallout>(service) : Find<Skyrim>(service);
        await Seed(game, fallout ? "Fallout4.exe" : "SkyrimSE.exe");
        await Seed(game, "Data/External.esm");
        var config = game.Locations[LocationId.AppData].Path / "plugins.txt";
        config.Parent.CreateDirectory();
        static byte[] WithBom(string value) => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(value)];
        var inactive = WithBom("# Свой порядок\nExternal.esm\n");
        await config.WriteAllBytesAsync(inactive);
        var manager = service.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Проверка зависимостей");
        await Install(service, profile.LoadoutId, ("Patch.esp", Plugin(fallout, false, "External.esm")));
        var emitter = game.GetGame().DiagnosticEmitters.OfType<MissingMasterEmitter>().Single();
        (await emitter.Diagnose(profile.Rebase(), default).ToArrayAsync()).Should().ContainSingle();
        var sync = game.GetGame().Synchronizer;
        await FluentActions.Awaiting(() => sync.Synchronize(profile.Rebase())).Should().ThrowAsync<InvalidDataException>();
        (await config.ReadAllBytesAsync()).Should().Equal(inactive);
        await config.WriteAllBytesAsync(WithBom("# Свой порядок\n*External.esm\n"));
        (await emitter.Diagnose(profile.Rebase(), default).ToArrayAsync()).Should().BeEmpty();
        await sync.Synchronize(profile.Rebase());
        (await config.ReadAllBytesAsync()).Should().Equal(WithBom("# Свой порядок\n*External.esm\n# Generated by NMA2\n*Patch.esp\n"));
    }

    [Fact]
    public async Task ProfileWithMissingMastersCannotDisplaceTheWorkingProfile()
    {
        await using var service = Open();
        var game = Find<Skyrim>(service);
        await Seed(game, "SkyrimSE.exe");
        var manager = service.GetRequiredService<ILoadoutManager>();
        var working = await manager.CreateLoadout(game, "Рабочий");
        var broken = await manager.CreateLoadout(game, "Отсутствует зависимость");
        await Install(service, working.LoadoutId, ("Good.esp", Plugin(false, false)));
        await Install(service, broken.LoadoutId, ("Bad.esp", Plugin(false, false, "Absent.esm")));
        var sync = game.GetGame().Synchronizer;
        await sync.Synchronize(working.Rebase());
        var config = game.Locations[LocationId.AppData].Path / "plugins.txt";
        var previous = await config.ReadAllBytesAsync();
        await FluentActions.Awaiting(() => sync.Synchronize(broken.Rebase()))
            .Should().ThrowAsync<InvalidDataException>().WithMessage("*Absent.esm*");
        manager.GetCurrentlyActiveLoadout(game).Value.Should().Be(working.LoadoutId);
        (await config.ReadAllBytesAsync()).Should().Equal(previous);
        var data = game.Locations[LocationId.Game].Path / "Data";
        (data / "Good.esp").FileExists.Should().BeTrue();
        (data / "Bad.esp").FileExists.Should().BeFalse();
    }
}
