using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NexusMods.Abstractions.Games;
using NexusMods.Games.DragonsDogma2;
using NexusMods.Sdk.Localization;
using Xunit;
using PreviewManifest = global::Nma2.Community.GameManifest;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PreviewSteamDiscoveryTests
{
    [Fact]
    public Task SelfTestKeepsTheCardWithoutResolvingOrReadingSteam() => InspectAsync(allowSystemLookup: false);

    [Fact]
    public Task OrdinaryStartupReadsTheSyntheticSteamLibrary() => InspectAsync(allowSystemLookup: true);

    [Fact]
    public Task StandaloneManifestRetainsSteamDiscovery() => InspectAsync(allowSystemLookup: null);

    private static async Task InspectAsync(bool? allowSystemLookup)
    {
        var root = Directory.CreateTempSubdirectory("preview-steam-");
        try
        {
            var game = root.CreateSubdirectory(Path.Join("steamapps", "common", "Synthetic"));
            var manifest = Path.Join(root.FullName, "steamapps", "appmanifest_2054970.acf");
            await File.WriteAllTextAsync(manifest, """
                "AppState" { "appid" "2054970" "StateFlags" "4" "installdir" "Synthetic" }
                """);

            var resolutions = 0;
            var reads = 0;
            var services = new ServiceCollection();
            if (allowSystemLookup is { } enabled) services.AddSingleton(new GamePreviewDiscovery(enabled));
            services.AddGameManifest<PreviewManifest>();
            Assert.Single(services, descriptor => descriptor.ServiceType == typeof(PreviewManifest.PreviewSteamRoots));
            services.RemoveAll<PreviewManifest.PreviewSteamRoots>();
            services.AddSingleton<PreviewManifest.PreviewSteamRoots>(_ =>
            {
                Interlocked.Increment(ref resolutions);
                return () =>
                {
                    Interlocked.Increment(ref reads);
                    return [root.FullName];
                };
            });

            using var provider = services.BuildServiceProvider();
            var card = Assert.Single(provider.GetServices<GamePreview>());
            var session = Assert.Single(provider.GetServices<GamePreviewSession>());
            Assert.Same(DragonsDogma2Game.ReadOnlyPreview, card);
            Assert.Same(card, session.Card);
            Assert.Empty(provider.GetServices<IGame>());
            Assert.Equal(0, reads);

            for (var attempt = 1; attempt <= 2; attempt++)
            {
                await session.CheckAsync(force: attempt == 2).WaitAsync(TimeSpan.FromSeconds(30));
                Assert.False(session.State.Reading);
                Assert.Null(session.State.Message);
                var result = Assert.IsType<GameInspection>(session.State.Result);
                if (allowSystemLookup is false)
                {
                    Assert.Equal(0, resolutions);
                    Assert.Equal(0, reads);
                    Assert.Empty(result.Candidates);
                    Assert.Null(result.Selected);
                    Assert.Equal(UiText.InspectMissing, result.Status);
                }
                else
                {
                    Assert.Equal(1, resolutions);
                    Assert.Equal(attempt, reads);
                    Assert.Equal(game.FullName, Assert.Single(result.Candidates));
                    Assert.Equal(game.FullName, result.Selected);
                    Assert.Equal(UiText.InspectMissingFile, result.Status);
                }
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
