using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Diagnostics.Emitters;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NSubstitute;
using NexusId = NexusMods.Sdk.NexusModsApi.NexusModsGameId;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewMutationGuardTests
{
    private sealed class Manifest : IGameManifest
    {
        public static int ApiVersion => 1;
        public static void Register(IServiceCollection services) => services.AddGameIntegration<Preview>();
    }

    // No real game, directory locator or optional manifest is needed by these tests.
    private sealed class Preview : IGame, IGameData<Preview>
    {
        internal const uint AppId = 4123456789;
        private Preview() { }

        public static GameId GameId { get; } = GameId.From("Synthetic.PreviewOnly");
        public static string DisplayName => "Synthetic preview";
        public static Optional<NexusId> NexusModsGameId => NexusId.From(55431);
        public static StoreIdentifiers RegisteredStores { get; } = new(GameId) { SteamAppIds = [AppId] };
        public static GamePreview ReadOnlyPreview { get; } = new(GameId, DisplayName,
            Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>());

        public StoreIdentifiers StoreIdentifiers => RegisteredStores;
        public IStreamFactory IconImage => ReadOnlyPreview.IconImage;
        public IStreamFactory TileImage => ReadOnlyPreview.TileImage;
        public ImmutableDictionary<LocationId, AbsolutePath> GetLocations(IFileSystem fileSystem, GameLocatorResult gameLocatorResult)
            => throw new NotSupportedException();
        public GamePath GetPrimaryFile(GameInstallation installation) => throw new NotSupportedException();
        public ILibraryItemInstaller[] LibraryItemInstallers => [];
        public IDiagnosticEmitter[] DiagnosticEmitters => [];
        public ILoadoutSynchronizer Synchronizer => throw new NotSupportedException();
        public ISortOrderManager SortOrderManager => throw new NotSupportedException();
    }

    private sealed class Unregistered(GameId game, NexusId nexus, StoreIdentifiers stores) : IGameData
    {
        public GameId GameId => game;
        public Optional<NexusId> NexusModsGameId => nexus;
        public StoreIdentifiers StoreIdentifiers => stores;
        public string DisplayName => "Synthetic private title";
        public IStreamFactory IconImage => Preview.ReadOnlyPreview.IconImage;
        public IStreamFactory TileImage => Preview.ReadOnlyPreview.TileImage;
        public ImmutableDictionary<LocationId, AbsolutePath> GetLocations(IFileSystem fileSystem, GameLocatorResult gameLocatorResult)
            => ImmutableDictionary<LocationId, AbsolutePath>.Empty.Add(LocationId.Game, gameLocatorResult.Path);
        public GamePath GetPrimaryFile(GameInstallation installation) => new(LocationId.Game, "marker.bin");
    }

    [Theory]
    [InlineData("Local")]
    [InlineData("Nexus")]
    [InlineData("Steam")]
    public async Task AnyMatchingPreviewIdentityRejectsManagementBeforeEvenTheFirstCommit(string match)
    {
        using var sandbox = new NmaFixture();
        var store = Substitute.For<IFileStore>();
        await using var services = Open(store);
        var registry = services.GetRequiredService<IGameRegistry>();
        Assert.Single(services.GetServices<GamePreview>(), item => item.GameId == Preview.GameId);
        Assert.DoesNotContain(services.GetServices<IGameData>(), item => item.GameId == Preview.GameId);
        var local = match == "Local" ? Preview.GameId : GameId.From("Synthetic.Alias");
        var nexus = match == "Nexus" ? Preview.NexusModsGameId.Value : NexusId.From(55432);
        var stores = new StoreIdentifiers(local) { SteamAppIds = match == "Steam" ? [21, Preview.AppId] : [] };
        var data = new Unregistered(local, nexus, stores);
        var fs = services.GetRequiredService<IFileSystem>();
        var marker = Path.Combine(sandbox.Root.FullName, "marker.bin");
        File.WriteAllText(marker, "fixture only");
        var candidate = new GameLocatorResult
        {
            Game = data,
            Path = fs.FromUnsanitizedFullPath(sandbox.Root.FullName),
            Store = GameStore.ManuallyAdded,
            StoreIdentifier = "synthetic",
            LocatorIds = [],
            Locator = NmaFixture.Game(services).LocatorResult.Locator,
        };
        var installation = new GameInstallation(candidate, GameLocations.Create(data.GetLocations(fs, candidate)));
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var tx = connection.Db.BasisTxId;
        Assert.False(registry.TryGetMetadata(installation, out _));

        async Task Refuse(Func<Task> call)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(call);
            Assert.DoesNotContain(sandbox.Root.FullName, error.Message);
            Assert.DoesNotContain(data.DisplayName, error.Message);
            Assert.Equal(tx, connection.Db.BasisTxId);
            Assert.False(registry.TryGetMetadata(installation, out _));
            Assert.Empty(GameInstallMetadata.All(connection.Db));
            Assert.Empty(Loadout.All(connection.Db));
            Assert.Empty(LocalFile.All(connection.Db));
            Assert.Equal("fixture only", File.ReadAllText(Assert.Single(sandbox.Root.GetFiles()).FullName));
            Assert.Empty(sandbox.Root.GetDirectories());
            AssertNoArchiveWrites(store);
        }

        await Refuse(async () => { await manager.ManageInstallation(installation); });
        await Refuse(async () => { await manager.CreateLoadout(installation, "preview-profile"); });
        await Refuse(async () => { await manager.UnManage(installation, runGc: false, cleanGameFolder: false); });
        await Refuse(async () => { await manager.UnManage(installation); });
    }

    [Fact]
    public async Task AbsentLoadoutCannotWriteADeletionMarker()
    {
        var store = Substitute.For<IFileStore>();
        await using var services = Open(store);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var connection = services.GetRequiredService<IConnection>();
        var invalid = LoadoutId.From(EntityId.From(789012345));
        Assert.False(Loadout.Load(connection.Db, invalid).IsValid());
        var tx = connection.Db.BasisTxId;
        await Assert.ThrowsAsync<KeyNotFoundException>(async () => await manager.DeleteLoadout(invalid));
        Assert.Equal(tx, connection.Db.BasisTxId);
        Assert.False(Loadout.Load(connection.Db, invalid).IsValid());
        Assert.Empty(Loadout.All(connection.Db));
        AssertNoArchiveWrites(store);
    }

    [Fact]
    public async Task DirectLibraryTargetRejectsPreviewIdBeforeBackingUpAnyBytes()
    {
        using var sandbox = new NmaFixture();
        var store = Substitute.For<IFileStore>();
        await using var services = Open(store);
        var library = services.GetRequiredService<ILibraryService>();
        var connection = services.GetRequiredService<IConnection>();
        var source = CreateArchive(services, sandbox.Root);
        var expected = SHA256.HashData(File.ReadAllBytes(source.ToString()));
        var tx = connection.Db.BasisTxId;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await library.AddLocalFile(source, Preview.GameId);
        });
        Assert.DoesNotContain(sandbox.Root.FullName, error.Message);
        Assert.Equal(tx, connection.Db.BasisTxId);
        Assert.Empty(LocalFile.All(connection.Db));
        Assert.Empty(LibraryItem.All(connection.Db));
        Assert.Equal(expected, SHA256.HashData(File.ReadAllBytes(Assert.Single(sandbox.Root.GetFiles()).FullName)));
        Assert.Empty(sandbox.Root.GetDirectories());
        AssertNoArchiveWrites(store);
    }

    [Fact]
    public async Task OrdinaryGameStillReceivesItsOwnProfileAndLibraryArchive()
    {
        using var sandbox = new NmaFixture();
        await using var services = Open();
        var game = NmaFixture.Game(services);
        Assert.NotEqual(Preview.GameId, game.Game.GameId);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var library = services.GetRequiredService<ILibraryService>();
        var source = CreateArchive(services, sandbox.Root);
        var expected = SHA256.HashData(File.ReadAllBytes(source.ToString()));
        var profile = await manager.CreateLoadout(game, "Managed fixture");
        var file = await library.AddLocalFile(source, game.Game.GameId);
        var db = services.GetRequiredService<IConnection>().Db;

        Assert.True(file.TargetGame.HasValue);
        Assert.Equal(game.Game.GameId, file.TargetGame.Value);
        Assert.Equal(profile.LoadoutId, manager.GetCurrentlyActiveLoadout(game).Value);
        Assert.Equal(profile.LoadoutId, Assert.Single(Loadout.All(db)).LoadoutId);
        Assert.Equal(game.Game.NexusModsGameId.Value, Assert.Single(GameInstallMetadata.All(db)).GameId);
        var hash = Assert.Single(LibraryArchive.Load(db, file.Id).Children).AsLibraryFile().Hash;
        Assert.True(await services.GetRequiredService<IFileStore>().HaveFile(hash));
        Assert.Equal(expected, SHA256.HashData(File.ReadAllBytes(source.ToString())));
    }

    private static void AssertNoArchiveWrites(IFileStore store) =>
        Assert.DoesNotContain(store.ReceivedCalls(), call =>
            call.GetMethodInfo().Name is nameof(IFileStore.BackupFiles) or nameof(IFileStore.ExtractFiles));

    private static ServiceProvider Open(IFileStore? store = null)
    {
        var services = Startup.AddTestServices(new ServiceCollection().AddLogging(),
            $"NMA2-Preview-{Guid.NewGuid():N}", inMemory: true, GameStore.ManuallyAdded);
        services.AddGameManifest<Manifest>();
        if (store != null) services.AddSingleton(store);
        return services.BuildServiceProvider();
    }

    private static AbsolutePath CreateArchive(IServiceProvider services, DirectoryInfo root)
    {
        var path = Path.Combine(root.FullName, "fixture.zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var content = new StreamWriter(archive.CreateEntry("mod.txt").Open());
        content.Write("fixture only");
        return services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path);
    }
}
