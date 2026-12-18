using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Sdk.Games;
using NexusMods.StandardGameLocators.TestHelpers.StubbedGames;

namespace NexusMods.UI.Tests;

public sealed class GameManifestTests
{
    private sealed class Example : IGameManifest
    {
        public static int ApiVersion => 1;
        public static void Register(IServiceCollection services) => services.AddGameIntegration<StubbedGame>();
    }

    private sealed class WrongVersion : IGameManifest
    {
        public static int ApiVersion => 2;
        public static void Register(IServiceCollection services) => throw new InvalidOperationException("Must not be called");
    }

    private sealed class MissingGame : IGameManifest
    {
        public static int ApiVersion => 1;
        public static void Register(IServiceCollection services) => services.AddSingleton(TimeProvider.System);
    }

    private sealed class Duplicate : IGameManifest
    {
        public static int ApiVersion => 1;
        public static void Register(IServiceCollection services)
        {
            services.AddSingleton(TimeProvider.System);
            services.AddGameIntegration<StubbedGame>();
            services.AddGameIntegration<Cyberpunk2077Game>();
        }
    }

    [Fact]
    public void ModuleRegistersOneSharedGameAndDescriptor()
    {
        var registrations = new ServiceCollection();
        registrations.AddGameManifest<Example>();
        using var provider = registrations.BuildServiceProvider();
        var game = Assert.Single(provider.GetServices<IGame>());
        var data = Assert.Single(provider.GetServices<IGameData>());
        Assert.Same(game, data);
        Assert.Same(game, provider.GetRequiredService<StubbedGame>());
        Assert.Equal(StubbedGame.GameId, data.GameId);
        Assert.Equal(StubbedGame.DisplayName, data.DisplayName);
        Assert.Equal(StubbedGame.NexusModsGameId, data.NexusModsGameId);
    }

    [Fact]
    public void UnsupportedOrConflictingModulesCannotPartiallyRegister()
    {
        var services = new ServiceCollection();
        services.AddGameIntegration<Cyberpunk2077Game>();
        var original = services.ToArray();
        Assert.Throws<NotSupportedException>(() => services.AddGameManifest<WrongVersion>());
        Assert.Equal(original, services);
        Assert.Throws<InvalidOperationException>(() => services.AddGameManifest<MissingGame>());
        Assert.Equal(original, services);
        Assert.Throws<InvalidOperationException>(() => services.AddGameManifest<Duplicate>());
        Assert.Equal(original, services);
        Assert.Throws<InvalidOperationException>(() => services.AddGameIntegration<Cyberpunk2077Game>());
        Assert.Equal(original, services);
    }
}
