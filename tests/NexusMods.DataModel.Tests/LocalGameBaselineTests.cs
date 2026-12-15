using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Backend;
using NexusMods.CrossPlatform;
using NexusMods.Games.Generic;
using NexusMods.Games.RedEngine;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Games.TestFramework;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;

namespace NexusMods.DataModel.Tests;

public sealed class LocalGameBaselineTests(ITestOutputHelper helper)
    : AIsolatedGameTest<LocalGameBaselineTests, Cyberpunk2077Game>(helper)
{
    protected override IServiceCollection AddServices(IServiceCollection services)
        => base.AddServices(services)
            .AddOSInterop()
            .AddRuntimeDependencies()
            .AddGenericGameSupport()
            .AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.61"), stores: [GameStore.ManuallyAdded])
            .AddRedEngineGames();

    private AbsolutePath Fixture(string name, bool settings = false)
    {
        GameInstallation.LocatorResult.Locator.Should().BeOfType<UniversalStubbedGameLocator<Cyberpunk2077Game>>();
        var file = GameInstallation.Locations[settings ? LocationId.AppData : LocationId.Game].Path.Combine(name);
        file.ToString().Should().Contain("NexusMods.Games.TestFramework-");
        file.Parent.CreateDirectory();
        return file;
    }

    [Fact]
    public async Task ResetWithoutAManifestPreservesTheLocalGameAndItsUpdates()
    {
        var original = Fixture("bin/game.dat");
        var settings = Fixture("settings.json", settings: true);
        var removed = Fixture("bin/old.dat");
        await original.WriteAllTextAsync("first");
        await settings.WriteAllTextAsync("user settings");
        await removed.WriteAllTextAsync("obsolete");
        var profile = await CreateLoadout();
        LoadoutItem.FindByLoadout(Connection.Db, profile).OfTypeLoadoutItemWithTargetPath().Should().BeEmpty();
        var added = Fixture("bin/patch.dat");
        await added.WriteAllTextAsync("store update");
        await original.WriteAllTextAsync("game update v2");
        removed.Delete();
        await Synchronizer.ReindexState(GameInstallation);
        await Synchronizer.Synchronize(profile);
        await LoadoutManager.UnManage(GameInstallation, runGc: false);
        (await added.ReadAllTextAsync()).Should().Be("store update");
        (await original.ReadAllTextAsync()).Should().Be("game update v2");
        (await settings.ReadAllTextAsync()).Should().Be("user settings");
        removed.FileExists.Should().BeFalse();
        LocalGameChange.All(Connection.Db).Should().BeEmpty();
    }

    [Fact]
    public async Task ExistingArchiveStillGetsAnIndependentGameBackupReference()
    {
        // Two originals already exist in the archive from a completely different mod.
        var a = Fixture("bin/original_a.txt");
        var b = Fixture("bin/original_b.txt");
        const string shared = "mods/shared.txt";
        await a.WriteAllTextAsync(shared);
        await b.WriteAllTextAsync(shared);
        var profile = await CreateLoadout();
        using var tx = Connection.BeginTransaction();
        var (_, hashes) = await AddModAsync(tx, [shared, "bin/original_a.txt", "bin/original_b.txt"], profile, "Demo");
        await tx.Commit();
        await Synchronizer.Synchronize(profile.Rebase());
        (await a.ReadAllTextAsync()).Should().Be("bin/original_a.txt");
        (await b.ReadAllTextAsync()).Should().Be("bin/original_b.txt");
        var original = hashes[0];
        GameBackedUpFile.All(Connection.Db).Where(file => file.Hash == original).Should().ContainSingle();
        await LoadoutManager.UnManage(GameInstallation, runGc: false);
        (await a.ReadAllTextAsync()).Should().Be(shared);
        (await b.ReadAllTextAsync()).Should().Be(shared);
        GameBackedUpFile.All(Connection.Db).Should().BeEmpty();
    }

    [Fact]
    public async Task UnmanageRemovesModOnlyFilesAndRestoresAnOverwrittenOriginal()
    {
        var original = Fixture("bin/original.txt");
        var added = Fixture("bin/new.txt");
        var modOnly = Fixture("mods/demo/extra.txt");
        await original.WriteAllTextAsync("base game");
        var profile = await CreateLoadout();
        await added.WriteAllTextAsync("added by update");
        await Synchronizer.ReindexState(GameInstallation);
        await Synchronizer.Synchronize(profile);
        using (var tx = Connection.BeginTransaction())
        {
            await AddModAsync(tx, ["bin/original.txt", "bin/new.txt", "mods/demo/extra.txt"], profile, "Demo");
            await tx.Commit();
        }
        await Synchronizer.Synchronize(profile.Rebase());
        (await original.ReadAllTextAsync()).Should().Be("bin/original.txt");
        (await added.ReadAllTextAsync()).Should().Be("bin/new.txt");
        modOnly.FileExists.Should().BeTrue();
        var neighbor = Fixture("mods/demo/my_note.txt");
        await neighbor.WriteAllTextAsync("owned by user");
        await LoadoutManager.UnManage(GameInstallation, runGc: false);
        (await original.ReadAllTextAsync()).Should().Be("base game");
        (await added.ReadAllTextAsync()).Should().Be("added by update");
        (await neighbor.ReadAllTextAsync()).Should().Be("owned by user");
        modOnly.FileExists.Should().BeFalse();
    }
}
