using System.Text;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed partial class GameIndexTests
{
    private sealed class IndexHashes(IServiceProvider provider, IFileStore store, TemporaryFileManager manager)
        : StubbedFileHasherService(provider, store, manager), IFileHashesService
    {
        internal GameFileRecord[] Files { get; set; } = [];
        internal string Version { get; set; } = "1.0";
        IEnumerable<GameFileRecord> IFileHashesService.GetGameFiles(LocatorIdsWithGameStore ids) => Files;

        bool IFileHashesService.TryGetVanityVersion(LocatorIdsWithGameStore ids, out VanityVersion version)
        {
            version = VanityVersion.From(Version);
            return true;
        }
    }

    private static ServiceProvider Open()
    {
        var services = Startup.AddTestServices(new ServiceCollection().AddLogging(), $"NMA2-Index-{Guid.NewGuid():N}",
                inMemory: true, GameStore.Steam)
            .AddSingleton<IFileHashesService, IndexHashes>()
            .BuildServiceProvider();
        services.GetServices<IGameLocator>().OfType<UniversalStubbedGameLocator<Cyberpunk2077Game>>().Single()
            .LocatorIds = [LocatorId.From("3976631895")];
        return services;
    }

    private static GameFileRecord ManifestFile(string name, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return new GameFileRecord
        {
            Path = new GamePath(LocationId.Game, name),
            Hash = Xx3Hasher.Hash(bytes),
            MinimalHash = Xx3Hasher.Hash(bytes),
            Size = Size.FromLong(bytes.Length),
        };
    }

    [Fact]
    public async Task StoreManifestOnlyReplacesAnOverrideWhenPathSizeAndContentMatch()
    {
        await using var services = Open();
        var game = NmaFixture.Game(services);
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        var changed = ManifestFile("external.dat", "original");
        var wrongSize = ManifestFile("different-size.dat", "modified") with { Size = Size.FromLong(9) };
        var same = ManifestFile("store.dat", "original");
        var hashes = Assert.IsType<IndexHashes>(services.GetRequiredService<IFileHashesService>());
        hashes.Files = [changed, wrongSize, same];
        var external = game.Locations.ToAbsolutePath(changed.Path);
        var different = game.Locations.ToAbsolutePath(wrongSize.Path);
        await external.WriteAllBytesAsync("modified"u8.ToArray());
        await different.WriteAllBytesAsync("modified"u8.ToArray());
        await game.Locations.ToAbsolutePath(same.Path).WriteAllBytesAsync("original"u8.ToArray());

        await game.GetGame().Synchronizer.Synchronize(profile.Rebase());
        var current = profile.Rebase();
        var entries = LoadoutOverridesGroup.FindByOverridesFor(current.Db, current.Id)
            .SelectMany(group => group.AsLoadoutItemGroup().Children.OfTypeLoadoutItemWithTargetPath())
            .ToDictionary(item => (GamePath)item.TargetPath);
        Assert.Contains(changed.Path, entries.Keys);
        Assert.Contains(wrongSize.Path, entries.Keys);
        Assert.DoesNotContain(same.Path, entries.Keys);
        Assert.True(entries[changed.Path].TryGetAsLoadoutFile(out var saved));
        Assert.Equal(ManifestFile("external.dat", "modified").Hash, saved.Hash);
        Assert.Equal("modified", await external.ReadAllTextAsync());
        Assert.Equal("modified", await different.ReadAllTextAsync());
        Assert.Contains(GameBackedUpFile.FindByGameInstall(current.Db, current.InstallationId), backup => backup.Hash == same.Hash);
    }
}
