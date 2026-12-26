using System.Collections.Immutable;
using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Diagnostics.Emitters;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NSubstitute;
using NexusId = NexusMods.Sdk.NexusModsApi.NexusModsGameId;

namespace NexusMods.UI.Tests;

internal sealed class PreviewActionFixture : IAsyncDisposable
{
    private sealed class Manifest : IGameManifest
    {
        public static int ApiVersion => 1;
        public static void Register(IServiceCollection services) => services.AddGameIntegration<Preview>();
    }

    // No real game, directory locator or optional manifest is needed by these tests.
    private sealed class Preview : IGame, IGameData<Preview>
    {
        internal const uint AppId = 4123456791;
        private Preview() { }

        public static GameId GameId { get; } = GameId.From("Synthetic.Retired");
        public static string DisplayName => "Synthetic preview";
        public static Optional<NexusId> NexusModsGameId => NexusId.From(55438);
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

    private readonly NmaFixture _sandbox = new();
    internal ServiceProvider Services { get; }
    internal IConnection Connection { get; }
    internal ILoadoutManager Manager { get; }
    internal ILibraryService Library { get; }
    internal IGarbageCollectorRunner Collector { get; } = Substitute.For<IGarbageCollectorRunner>();
    internal GameInstallation Game { get; }
    internal static GameId ProtectedGame => Preview.GameId;
    internal static NexusId ProtectedNexusId => Preview.NexusModsGameId.Value;

    public PreviewActionFixture()
    {
        Collector.RunAsync().Returns(Task.CompletedTask);
        Collector.RunWithMode(GarbageCollectorRunMode.DoNotRun).Returns(Task.CompletedTask);
        Services = Startup.AddTestServices(new ServiceCollection().AddLogging(),
                $"{_sandbox.Root.Name}/data", inMemory: true, GameStore.ManuallyAdded)
            .AddGameManifest<Manifest>().AddSingleton(Collector).BuildServiceProvider();
        Connection = Services.GetRequiredService<IConnection>();
        Manager = Services.GetRequiredService<ILoadoutManager>();
        Library = Services.GetRequiredService<ILibraryService>();
        Game = NmaFixture.Game(Services);
        Assert.Single(Services.GetServices<GamePreview>(), game => game.GameId == ProtectedGame);
        Assert.DoesNotContain(Services.GetServices<IGameData>(), game => game.GameId == ProtectedGame);
    }

    internal async Task<LocalFile.ReadOnly> Archive(string name, string version = "1.0")
    {
        var path = VersionCatalogTests.Archive(_sandbox.Root, name, version, name);
        var fs = Services.GetRequiredService<IFileSystem>();
        return await Library.AddLocalFile(fs.FromUnsanitizedFullPath(path));
    }

    internal async Task<LoadoutItemGroup.ReadOnly> Install(LoadoutId target, LocalFile.ReadOnly source)
    {
        await Manager.InstallItem(LibraryItem.Load(Connection.Db, source.Id), target);
        return Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(Connection.Db, source.Id),
            link => link.AsLoadoutItem().LoadoutId == target).AsLoadoutItemGroup();
    }

    internal async Task<Loadout.ReadOnly> Retire(LoadoutId profile)
    {
        // Only this profile changes owner. An active sibling may keep using the same archive.
        using var edit = Connection.BeginTransaction();
        var imported = new GameInstallMetadata.New(edit)
        {
            Store = GameStore.ManuallyAdded,
            Path = Path.Combine(_sandbox.Root.FullName, "absent"),
            GameId = ProtectedNexusId,
            Name = Preview.DisplayName,
        };
        edit.Add(profile, Loadout.Installation, imported.Id);
        await edit.Commit();
        var result = Loadout.Load(Connection.Db, profile);
        Assert.True(result.IsValid());
        Assert.Equal(ProtectedNexusId, result.Installation.GameId);
        Assert.False(Services.GetRequiredService<IGameRegistry>().TryGetGameInstallation(result, out _));
        return result;
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        _sandbox.Dispose();
    }
}
