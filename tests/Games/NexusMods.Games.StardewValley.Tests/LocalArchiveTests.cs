using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Features.Updates;
using NexusMods.Backend;
using NexusMods.Games.StardewValley.Models;
using NexusMods.Games.StardewValley.WebAPI;
using NexusMods.Games.TestFramework;
using NexusMods.Sdk.Settings;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;

namespace NexusMods.Games.StardewValley.Tests;

public sealed class LocalArchiveTests(ITestOutputHelper helper) : AIsolatedGameTest<LocalArchiveTests, StardewValley>(helper)
{
    protected override IServiceCollection AddServices(IServiceCollection services) =>
        base.AddServices(services)
            .AddStardewValley()
            .AddUniversalGameLocator<StardewValley>(new Version(1, 6, 14),
                new Dictionary<RelativePath, byte[]> { ["Stardew Valley.deps.json"] = "{}"u8.ToArray() },
                [GameStore.ManuallyAdded]);

    [Fact]
    public async Task DiagnosticsDoNotContactSmapiWithoutOptIn()
    {
        var settings = ServiceProvider.GetRequiredService<ISettingsManager>();
        settings.Get<StardewValleySettings>().AllowSmapiLookups.Should().BeFalse();
        var api = ServiceProvider.GetRequiredService<ISMAPIWebApi>();
        // The disabled path must return before inspecting the OS or constructing the HTTP client.
        var results = await api.GetModDetails(null!, null!, null!, ["test.flowers"]);
        results.Should().BeEmpty();
        for (var i = 0; i < 12; i++)
            settings.Set(new StardewValleySettings { AllowSmapiLookups = i % 2 == 1 });

        await settings.FlushAsync();
        var storage = ServiceProvider.GetRequiredService<DefaultStorageBackend>().Backend as IAsyncStorageBackend;
        storage.Should().NotBeNull();
        (await storage!.Load<StardewValleySettings>(null, CancellationToken.None))!.AllowSmapiLookups.Should().BeTrue();
        var id = typeof(StardewValleySettings).FullName!;
        Setting.FindByName(Connection.Db, id).Should().ContainSingle();
        settings.GetDefault<StardewValleySettings>().AllowSmapiLookups.Should().BeFalse();
        (await api.GetModDetails(null!, null!, null!, [])).Should().BeEmpty();
        var latest = new StardewValleySettings();
        settings.Set(latest);
        latest.AllowSmapiLookups = true;
        await settings.FlushAsync();
        (await storage.Load<StardewValleySettings>(null, CancellationToken.None))!.AllowSmapiLookups.Should().BeFalse();
        settings.Set(new StardewValleySettings());
        (await api.GetModDetails(null!, null!, null!, ["test.flowers"])).Should().BeEmpty();
    }

    private static string Pack(AbsolutePath folder, string name, string path, string manifest)
    {
        var file = folder.Combine(name + ".zip").ToString();
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry($"{path}/manifest.json").Open(), new UTF8Encoding(false));
        writer.Write(manifest);
        return file;
    }

    [Fact]
    public async Task ImportContentPackThenApplyAndReturnToOriginalProfile()
    {
        GameInstallation.LocatorResult.Locator.Should().BeOfType<UniversalStubbedGameLocator<StardewValley>>();
        var game = GameInstallation.Locations[LocationId.Game].Path;
        game.ToString().Should().Contain("NexusMods.Games.TestFramework-");
        var original = await CreateLoadout();
        await using var local = TemporaryFileManager.CreateFolder("Проверка SMAPI");
        var flowers = Pack(local.Path, "Цветы", "Цветы", """
            {"Name":"Цветы","Author":"NMA2","Description":"Fixture","UniqueID":"test.flowers",
             "Version":"1.0.0","ContentPackFor":{"UniqueID":"test.framework","MinimumVersion":"1.2.0"}}
            """);
        var framework = Pack(local.Path, "Основы", "Mods/Framework", """
            {"Name":"Framework","Author":"NMA2","Description":"Fixture","UniqueID":"Test.Framework",
             "Version":"1.2.1","EntryDll":"Fixture.dll"}
            """);

        var missing = await ArchiveReview.ScanAsync([flowers], CancellationToken.None);
        missing.Totals.Dependencies.Should().Be(1);
        string[] paths = [framework, flowers];
        var together = await ArchiveReview.ScanAsync(paths, CancellationToken.None);
        together.CanImport.Should().BeTrue();
        together.Totals.Dependencies.Should().Be(0);
        var profiles = new ProfileActions(ServiceProvider);
        var draft = await profiles.ImportAsync(original.LoadoutId, "Цветы", paths, together, new Progress<int>(), CancellationToken.None);
        var mod = game.Combine("Mods/Цветы/manifest.json");
        var dependency = game.Combine("Mods/Framework/manifest.json");
        mod.FileExists.Should().BeFalse();
        dependency.FileExists.Should().BeFalse();
        var copy = Loadout.Load(Connection.Db, draft);
        SMAPIManifestLoadoutFile.All(Connection.Db).Should().HaveCount(2);
        LoadoutItem.FindByLoadout(Connection.Db, original).OfTypeLoadoutItemWithTargetPath().Should().BeEmpty();

        await Synchronizer.Synchronize(copy);
        (await mod.ReadAllTextAsync()).Should().Contain("test.flowers");
        (await dependency.ReadAllTextAsync()).Should().Contain("Test.Framework");
        game.Combine("Mods/Mods/Framework/manifest.json").FileExists.Should().BeFalse();
        await Synchronizer.Synchronize(original.Rebase());
        mod.FileExists.Should().BeFalse();
        dependency.FileExists.Should().BeFalse();
        (await game.Combine("Stardew Valley.deps.json").ReadAllTextAsync()).Should().Be("{}");
    }
}
