using System.Collections.Immutable;
using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Diagnostics.Emitters;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Games.DragonsDogma2;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using Xunit;
using PreviewManifest = global::Nma2.Community.GameManifest;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PreviewRegistrationTests
{
    [Fact]
    public async Task PrototypePublishesOnlyAnImmutableCardAndNoManagedGame()
    {
        var services = new ServiceCollection();
        services.AddGameManifest<PreviewManifest>();
        using var provider = services.BuildServiceProvider();
        var preview = Assert.Single(provider.GetServices<GamePreview>());
        Assert.Same(DragonsDogma2Game.ReadOnlyPreview, preview);
        Assert.Equal(GameId.From("REEngine.DragonsDogma2"), preview.GameId);
        Assert.Equal("Dragon’s Dogma 2", preview.DisplayName);
        Assert.True(DragonsDogma2Game.NexusModsGameId.HasValue);
        Assert.Equal(6234u, DragonsDogma2Game.NexusModsGameId.Value.Value);
        Assert.Equal(2054970u, Assert.Single(DragonsDogma2Game.RegisteredStores.SteamAppIds));
        Assert.Equal(DragonsDogma2Game.Key, DragonsDogma2Game.Installation.GameKey);
        Assert.Equal(DragonsDogma2Game.Key, DragonsDogma2Game.Packages.Key);
        Assert.Equal("DD2.exe", DragonsDogma2Game.Installation.Executable);
        Assert.Empty(provider.GetServices<IGame>());
        Assert.Empty(provider.GetServices<IGameData>());
        Assert.Null(provider.GetService<DragonsDogma2Game>());
        Assert.Throws<InvalidOperationException>(() => services.AddGame<DragonsDogma2Game>());

        foreach (var image in new[] { preview.IconImage, preview.TileImage })
        {
            await using var stream = await image.GetStreamAsync();
            var signature = new byte[8];
            await stream.ReadExactlyAsync(signature);
            Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, signature);
        }
    }

    [Fact]
    public void RepeatedManifestWrongApiAndInternalCollisionLeaveNoDescriptorsBehind()
    {
        var services = new ServiceCollection();
        var initial = services.ToArray();
        Assert.Throws<InvalidOperationException>(() => services.AddGameManifest<ConflictingModule>());
        Assert.Equal(initial, services);
        Assert.Throws<NotSupportedException>(() => services.AddGameManifest<UnsupportedModule>());
        Assert.Equal(initial, services);
        services.AddGameManifest<PreviewManifest>();
        var registered = services.ToArray();
        Assert.Throws<InvalidOperationException>(() => services.AddGameManifest<PreviewManifest>());
        Assert.Equal(registered, services);
    }

    [Fact]
    public void ExternalAndLocalIdentitiesAndStoreProductsAreReservedInEitherOrder()
    {
        CheckBothOrders<LocalCollision>();
        CheckBothOrders<ExternalCollision>();
        CheckBothOrders<StoreCollision>();
    }

    private static void CheckBothOrders<T>()
    {
        var services = new ServiceCollection();
        services.AddGameIntegration<OtherGame<T>>();
        var first = services.ToArray();
        Assert.Throws<InvalidOperationException>(() => services.AddGameManifest<PreviewManifest>());
        Assert.Equal(first, services);
        var reversed = new ServiceCollection();
        reversed.AddGameManifest<PreviewManifest>();
        var second = reversed.ToArray();
        Assert.Throws<InvalidOperationException>(() => reversed.AddGameIntegration<OtherGame<T>>());
        Assert.Equal(second, reversed);
    }

    [Fact]
    public void LegacyStoreConflictBlocksBothAnEarlyPreviewAndALocator()
    {
        var services = new ServiceCollection();
        services.AddGameManifest<PreviewManifest>();
        services.AddGameIntegration<OtherGame<LegacyCollision>>();
        using var provider = services.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<GamePreview>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IGameData>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IGame>());
    }

    [Fact]
    public void SameNumberInDifferentStoresDoesNotRegisterASecondManagedGame()
    {
        var services = new ServiceCollection();
        services.AddGameIntegration<OtherGame<DifferentStore>>();
        services.AddGameManifest<PreviewManifest>();
        using var provider = services.BuildServiceProvider();
        var managed = Assert.Single(provider.GetServices<IGame>());
        Assert.Same(managed, Assert.Single(provider.GetServices<IGameData>()));
        Assert.Same(managed, provider.GetRequiredService<OtherGame<DifferentStore>>());
        Assert.Equal(2054970L, Assert.Single(managed.StoreIdentifiers.GOGProductIds));
        Assert.NotEqual(managed.GameId, Assert.Single(provider.GetServices<GamePreview>()).GameId);
    }

    private sealed class ConflictingModule : IGameManifest
    {
        public static int ApiVersion => 1;

        public static void Register(IServiceCollection services)
        {
            services.AddSingleton(TimeProvider.System);
            services.AddGameIntegration<DragonsDogma2Game>();
            services.AddGameIntegration<OtherGame<StoreCollision>>();
        }
    }

    private sealed class UnsupportedModule : IGameManifest
    {
        public static int ApiVersion => 2;
        public static void Register(IServiceCollection services) => throw new InvalidOperationException("Must not register");
    }

    private sealed class LocalCollision;
    private sealed class ExternalCollision;
    private sealed class StoreCollision;
    private sealed class LegacyCollision;
    private sealed class DifferentStore;

    private sealed class OtherGame<T> : IGame, IGameData<OtherGame<T>>
    {
        public static GameId GameId { get; } = typeof(T) == typeof(LocalCollision)
            ? DragonsDogma2Game.GameId
            : GameId.From($"Fixture.{typeof(T).Name}");

        public static string DisplayName => "Fixture game";

        public static Optional<Sdk.NexusModsApi.NexusModsGameId> NexusModsGameId =>
            Sdk.NexusModsApi.NexusModsGameId.From(typeof(T) == typeof(ExternalCollision) ? 6234u : 9876543u);

        public static StoreIdentifiers? RegisteredStores => typeof(T) == typeof(LegacyCollision) ? null : Products;

        private static StoreIdentifiers Products { get; } = typeof(T) == typeof(DifferentStore)
            ? new StoreIdentifiers(GameId) { GOGProductIds = [2054970L] }
            : new StoreIdentifiers(GameId)
            {
                SteamAppIds = [typeof(T) == typeof(StoreCollision) || typeof(T) == typeof(LegacyCollision) ? 2054970u : 7u],
            };

        public StoreIdentifiers StoreIdentifiers => Products;
        public IStreamFactory IconImage => throw new InvalidOperationException();
        public IStreamFactory TileImage => throw new InvalidOperationException();
        public ILibraryItemInstaller[] LibraryItemInstallers => throw new InvalidOperationException();
        public IDiagnosticEmitter[] DiagnosticEmitters => throw new InvalidOperationException();
        public ILoadoutSynchronizer Synchronizer => throw new InvalidOperationException();
        public ISortOrderManager SortOrderManager => throw new InvalidOperationException();

        public ImmutableDictionary<LocationId, AbsolutePath> GetLocations(IFileSystem fileSystem, GameLocatorResult gameLocatorResult) =>
            throw new InvalidOperationException();

        public GamePath GetPrimaryFile(GameInstallation installation) => throw new InvalidOperationException();
    }
}
