using System.Collections;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.Collections;
using NexusMods.HyperDuck;
using NexusMods.HyperDuck.Internals;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class LiveQueryLifetimeTests(AvaloniaApp app)
{
    [Fact]
    public async Task ClosingTheLibraryUnregistersItsQueryAndReopeningShowsCurrentCollections()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Выбор коллекции");

        await WindowHost.OnUi(async () =>
        {
            var library = ActivatorUtilities.CreateInstance<LibraryViewModel>(services, profile.LoadoutId);
            var initial = RegistrationCount(connection);
            var first = Assert.Single(CollectionGroup.All(connection.Db));
            using (library.Activator.Activate())
            {
                await Until(() => library.InstallationTargets.Count == 1);
                Assert.Equal(first.CollectionGroupId, library.InstallationTargets[0].Id);
                var second = await CollectionCreator.CreateNewCollectionGroup(connection, profile.LoadoutId, "Вторая");
                await Until(() => library.InstallationTargets.Any(target =>
                    target.Id == second.CollectionGroupId && target.Name == "Вторая"));
                using var tx = connection.BeginTransaction();
                tx.Add(second.Id, LoadoutItem.Name, "Переименовано");
                await tx.Commit();
                await Until(() => library.InstallationTargets.Any(target =>
                    target.Id == second.CollectionGroupId && target.Name == "Переименовано"));
                Assert.Equal(2, library.InstallationTargets.Count);
            }

            Assert.Equal(initial, RegistrationCount(connection));
            var third = await CollectionCreator.CreateNewCollectionGroup(connection, profile.LoadoutId, "Третья");
            using (library.Activator.Activate())
            {
                await Until(() => library.InstallationTargets.Count == 3);
                Assert.Equal("Третья", library.InstallationTargets.Single(target => target.Id == third.CollectionGroupId).Name);
                await manager.RemoveCollection(third.CollectionGroupId);
                await Until(() => library.InstallationTargets.Count == 2);
                Assert.DoesNotContain(library.InstallationTargets, target => target.Id == third.CollectionGroupId);
            }
            Assert.Equal(initial, RegistrationCount(connection));
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EachObserverOwnsItsQueryUntilItStops(bool sortOrder)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var game = NmaFixture.Game(services);
        Assert.True(game.Game.NexusModsGameId.HasValue);
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Запросы профиля");

        IDisposable Subscribe() => sortOrder
            ? SortOrderQueries.TrackLoadoutItemChanges(connection, game.Game.NexusModsGameId.Value).Subscribe(_ => { })
            : LoadoutQueries2.RevisionsWithChildUpdates(connection, profile.LoadoutId).Subscribe(_ => { });

        var initial = RegistrationCount(connection);
        using (var first = Subscribe())
        {
            Assert.Equal(initial + 1, RegistrationCount(connection));
            using (Subscribe())
            {
                Assert.Equal(initial + 2, RegistrationCount(connection));
            }
            Assert.Equal(initial + 1, RegistrationCount(connection));
        }
        Assert.Equal(initial, RegistrationCount(connection));
    }

    private static async Task Until(Func<bool> reached)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!reached()) await Task.Delay(25, timeout.Token);
    }

    // HyperDuck 0.28.2 exposes FlushQueries but no public count of registered live queries.
    private static int RegistrationCount(IConnection connection)
    {
        const BindingFlags fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var updater = Assert.IsType<Lazy<LiveQueryUpdater>>(
            typeof(DuckDB).GetField("LiveQueryUpdater", fields)?.GetValue(connection.DuckDBQueryEngine));
        if (!updater.IsValueCreated) return 0;
        var queries = typeof(LiveQueryUpdater).GetField("_liveQueries", fields)?.GetValue(updater.Value);
        return Assert.IsAssignableFrom<ICollection>(queries).Count;
    }
}
