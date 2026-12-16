using System.Text;
using System.Xml.Linq;
using K4os.Compression.LZ4;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Files.Diff;
using NexusMods.Games.Larian.BaldursGate3;
using NexusMods.Games.Larian.BaldursGate3.Emitters;
using NexusMods.Games.Larian.BaldursGate3.Utils.LsxXmlParsing;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.UI.Tests;

public sealed partial class GameSupportTests
{
    private static byte[] Pak(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "BG3", "PakFiles", name));
    private const string AllItems = "44c1adf4-9b2e-47e9-b20b-c090d837b98a";

    [Theory]
    [InlineData("new")]
    [InlineData("patch7")]
    [InlineData("legacy")]
    public async Task BaldursGateMergesEnabledModulesAndPreservesUnmanagedEntries(string example)
    {
        await using var service = Open();
        var game = Find<BaldursGate3>(service);
        await Seed(game, "bin/bg3_dx11.exe");
        var destination = game.Locations.ToAbsolutePath(Bg3Constants.ModSettingsPath);
        var save = destination.Parent.Combine("Savegames/Story/a.lsv");
        save.Parent.CreateDirectory();
        await save.WriteAllTextAsync("untouched");
        string? before = null;
        if (example == "patch7")
        {
            before = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "BG3", "ModsettingsFiles",
                "example-modsettings-Patch7-Hotfix27.lsx"));
        }
        if (example == "legacy")
        {
            var xml = XDocument.Parse(ModsettingsFileFormat.SerializeModsettingsLoadOrder([]));
            xml.Declaration!.Encoding = "utf-8";
            xml.Descendants("node").First(n => (string?)n.Attribute("id") == "Mods")
                .AddBeforeSelf(new XElement("node", new XAttribute("id", "ModOrder"), new XElement("children")));
            xml.Root!.Add(new XElement("region", new XAttribute("id", "PreserveMe")));
            before = xml.ToString();
        }
        if (before != null) await destination.WriteAllTextAsync(before);
        var manager = service.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Профиль Фаэруна");
        var group = await Install(service, profile.LoadoutId, ("Mods/AllItems.pak", Pak("AllItems.pak")));
        var sync = game.GetGame().Synchronizer;
        var pak = game.Locations[Bg3Constants.ModsLocationId].Path / "AllItems.pak";
        var preview = await Preview(profile.Rebase(), Bg3Constants.ModSettingsPath);
        preview.ChangeType.Should().Be(before == null ? FileChangeType.Added : FileChangeType.Modified);
        pak.FileExists.Should().BeFalse();
        destination.FileExists.Should().Be(before != null);
        await sync.Synchronize(profile.Rebase());
        pak.FileExists.Should().BeTrue();
        var first = await destination.ReadAllTextAsync();
        first.Should().Contain("GustavDev");
        var entries = ModsettingsFileFormat.DeserializeModsettingsLoadOrder(first);
        entries.Count(d => d.Uuid == AllItems).Should().Be(1);
        if (example == "patch7") entries.Should().HaveCount(144);
        if (example == "legacy")
        {
            first.Should().Contain("PreserveMe");
            first.Split(AllItems).Should().HaveCount(3);
        }
        await sync.Synchronize(profile.Rebase());
        (await destination.ReadAllTextAsync()).Should().Be(first);
        await Disable(service, group);
        await sync.Synchronize(profile.Rebase());
        pak.FileExists.Should().BeFalse();
        var final = await destination.ReadAllTextAsync();
        final.Should().NotContain(AllItems).And.Contain("GustavDev");
        if (before != null) XNode.DeepEquals(XDocument.Parse(final), XDocument.Parse(before)).Should().BeTrue();
        (await save.ReadAllTextAsync()).Should().Be("untouched");
        await manager.DeactivateCurrentLoadout(game);
        if (before != null) (await destination.ReadAllTextAsync()).Should().Be(before);
        else destination.FileExists.Should().BeFalse();
    }

    [Theory]
    [InlineData("invalid-pak")]
    [InlineData("duplicate-id")]
    [InlineData("invalid-xml")]
    public async Task BaldursGateRejectsBrokenSettingsAndInvalidPackagesBeforeDeployment(string problem)
    {
        await using var service = Open();
        var game = Find<BaldursGate3>(service);
        await Seed(game, "bin/bg3.exe");
        var configuration = game.Locations.ToAbsolutePath(Bg3Constants.ModSettingsPath);
        configuration.Parent.CreateDirectory();
        var original = problem == "invalid-xml" ? "<save><region" : ModsettingsFileFormat.SerializeModsettingsLoadOrder([]).Replace("utf-16", "utf-8");
        await configuration.WriteAllTextAsync(original);
        var manager = service.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "До установки");
        var bytes = Pak(problem == "invalid-pak" ? "malformed.pak" : "AllItems.pak");
        await Install(service, profile.LoadoutId, ("Example.pak", bytes));
        if (problem == "duplicate-id") await Install(service, profile.LoadoutId, ("Another.pak", bytes));
        if (problem != "invalid-xml")
        {
            var emitter = game.GetGame().DiagnosticEmitters.OfType<DependencyDiagnosticEmitter>().Single();
            (await emitter.Diagnose(profile.Rebase(), default).ToArrayAsync()).Should().NotBeEmpty();
        }
        await FluentActions.Awaiting(() => game.GetGame().Synchronizer.Synchronize(profile.Rebase()))
            .Should().ThrowAsync<InvalidDataException>();
        (await configuration.ReadAllTextAsync()).Should().Be(original);
        game.Locations[Bg3Constants.ModsLocationId].Path.Combine("Example.pak").FileExists.Should().BeFalse();
    }

    [Fact]
    public async Task BaldursGateChecksOnlyTheWinningPackageAndEnabledDependencies()
    {
        await using var service = Open();
        var game = Find<BaldursGate3>(service);
        await Seed(game, "bin/bg3.exe");
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Проверка пакетов");
        var emitter = game.GetGame().DiagnosticEmitters.OfType<DependencyDiagnosticEmitter>().Single();
        var issues = () => emitter.Diagnose(profile.Rebase(), default).ToArrayAsync();
        var first = await Install(service, profile.LoadoutId, ("Example.pak", Pak("Waypoint Inside Emerald Grove.pak")));
        (await issues()).Should().HaveCountGreaterThanOrEqualTo(2);
        var second = await Install(service, profile.LoadoutId, ("Example.pak", Pak("AllItems.pak")));
        (await issues()).Should().BeEmpty();
        var sync = game.GetGame().Synchronizer;
        await sync.Synchronize(profile.Rebase());
        var config = game.Locations.ToAbsolutePath(Bg3Constants.ModSettingsPath);
        (await config.ReadAllTextAsync()).Should().Contain(AllItems).And.NotContain("WaypointInsideEmeraldGrove");
        await Disable(service, second);
        (await issues()).Should().HaveCountGreaterThanOrEqualTo(2);
        await Disable(service, first);
        (await issues()).Should().BeEmpty();
    }

    [Fact]
    public async Task BaldursGatePreservesOtherProfileSettingsAcrossDeactivation()
    {
        await using var service = Open();
        var game = Find<BaldursGate3>(service);
        await Seed(game, "bin/bg3.exe");
        var manager = service.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Проверка изменений");
        await Install(service, profile.LoadoutId, ("Example.pak", Pak("AllItems.pak")));
        await game.GetGame().Synchronizer.Synchronize(profile.Rebase());
        var config = game.Locations.ToAbsolutePath(Bg3Constants.ModSettingsPath);
        var modified = XDocument.Parse(await config.ReadAllTextAsync());
        modified.Root!.Add(new XElement("region", new XAttribute("id", "NewSettings")));
        await config.WriteAllTextAsync(modified.ToString());
        await manager.DeactivateCurrentLoadout(game);
        (await config.ReadAllTextAsync()).Should().Contain("NewSettings").And.Contain("GustavDev").And.NotContain(AllItems);
    }

    // An LSPK v18 with one uncompressed file and an LZ4-compressed directory.
    private static byte[] Package(string path, string text)
    {
        var contents = Encoding.UTF8.GetBytes(text);
        using var directory = new MemoryStream();
        using var entry = new BinaryWriter(directory);
        entry.Write(Encoding.UTF8.GetBytes(path));
        directory.Position = 256;
        entry.Write(40u);
        entry.Write(0u);
        entry.Write(contents.Length);
        entry.Write(0);
        var raw = directory.ToArray();
        var compressed = new byte[LZ4Codec.MaximumOutputSize(raw.Length)];
        var count = LZ4Codec.Encode(raw, 0, raw.Length, compressed, 0, compressed.Length);
        using var output = new MemoryStream();
        using var pack = new BinaryWriter(output);
        pack.Write("LSPK"u8);
        pack.Write(18u);
        pack.Write(40L + contents.Length);
        pack.Write(count + 8);
        pack.Write(new byte[18]);
        pack.Write((ushort)1);
        pack.Write(contents);
        pack.Write(1);
        pack.Write(count);
        pack.Write(compressed, 0, count);
        return output.ToArray();
    }

    private static byte[] ModulePackage(string name, string uuid, string? dependency = null)
    {
        var node = dependency == null ? "" : $"""
            <node id="ModuleShortDesc">
                <attribute id="UUID" value="{dependency}" />
                <attribute id="Name" value="Required" />
                <attribute id="Version64" value="1" />
            </node>
            """;
        return Package($"Mods/{name}/meta.lsx", $"""
            <save><region id="Config"><node id="root"><children>
            <node id="Dependencies"><children>{node}</children></node>
            <node id="ModuleInfo">
                <attribute id="Folder" value="{name}" />
                <attribute id="Name" value="{name}" />
                <attribute id="UUID" value="{uuid}" />
                <attribute id="Version64" value="1" />
            </node>
            </children></node></region></save>
            """);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BaldursGateOrdersByUuidAndRejectsCycles(bool cycle)
    {
        const string required = "f625e1f1-27a2-44be-94f8-253006d85700";
        const string dependent = "77028beb-8bde-4d0c-a7d6-a25538470e71";
        await using var service = Open();
        var game = Find<BaldursGate3>(service);
        await Seed(game, "bin/bg3_dx11.exe");
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Порядок загрузки");
        await Install(service, profile.LoadoutId, ("A.pak", ModulePackage("Addon", dependent, required)));
        await Install(service, profile.LoadoutId, ("Z.pak", ModulePackage("Library", required, cycle ? dependent : null)));
        var config = game.Locations.ToAbsolutePath(Bg3Constants.ModSettingsPath);
        var sync = game.GetGame().Synchronizer;
        var emitter = game.GetGame().DiagnosticEmitters.OfType<DependencyDiagnosticEmitter>().Single();
        var diagnostics = await emitter.Diagnose(profile.Rebase(), default).ToArrayAsync();
        if (cycle)
        {
            diagnostics.Should().ContainSingle();
            await FluentActions.Awaiting(() => sync.Synchronize(profile.Rebase())).Should().ThrowAsync<InvalidDataException>();
            config.FileExists.Should().BeFalse();
            return;
        }
        diagnostics.Should().BeEmpty();
        await sync.Synchronize(profile.Rebase());
        ModsettingsFileFormat.DeserializeModsettingsLoadOrder(await config.ReadAllTextAsync())
            .Select(item => item.Uuid).Should().ContainInOrder(required, dependent);
    }

    [Fact]
    public async Task BaldursGateResourceOnlyOverridesNeedNoModuleEntry()
    {
        await using var service = Open();
        var game = Find<BaldursGate3>(service);
        await Seed(game, "bin/bg3.exe");
        var profile = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Замена ресурсов");
        var mod = await Install(service, profile.LoadoutId, ("Textures.pak", Package("Public/Example/Test.dds", "fixture")));
        var emitter = game.GetGame().DiagnosticEmitters.OfType<DependencyDiagnosticEmitter>().Single();
        (await emitter.Diagnose(profile.Rebase(), default).ToArrayAsync()).Should().BeEmpty();
        var sync = game.GetGame().Synchronizer;
        await sync.Synchronize(profile.Rebase());
        var file = game.Locations[Bg3Constants.ModsLocationId].Path / "Textures.pak";
        file.FileExists.Should().BeTrue();
        game.Locations.ToAbsolutePath(Bg3Constants.ModSettingsPath).FileExists.Should().BeFalse();
        await Disable(service, mod);
        await sync.Synchronize(profile.Rebase());
        file.FileExists.Should().BeFalse();
    }
}
