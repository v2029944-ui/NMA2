using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Features.Updates;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class UpdateRevalidationTests
{
    public enum Change { NewVersion, Pinned, AnotherProfile }

    [Theory]
    [InlineData(Change.NewVersion)]
    [InlineData(Change.Pinned)]
    [InlineData(Change.AnotherProfile)]
    public async Task ChangingTheLibraryAfterPreparationRequiresFreshConsent(Change change)
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        using var catalog = new VersionCatalog(services);
        using var writer = new VersionCatalog(services);
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var installation = services.GetRequiredService<IGameRegistry>().LocateGameInstallations()
            .Single(x => x.LocatorResult.Locator is UniversalStubbedGameLocator<Cyberpunk2077Game>);
        var id = (await manager.CreateLoadout(installation, $"Review {change}")).LoadoutId;
        var root = Directory.CreateTempSubdirectory("NMA2-consent-");
        try
        {
            string FileFor(string version) => VersionCatalogTests.Archive(root, $"Harbour {change}", version, $"port-{change}");
            var items = await catalog.AddArchivesAsync([FileFor("1.0"), FileFor("1.1")], default);
            var source = items[0].Id;
            await manager.InstallItem(LibraryItem.Load(connection.Db, source), id);
            var choice = Assert.Single(await catalog.ReadAsync(id, default), row => row.File.Id == source);
            Assert.Equal(items[1].Id, choice.Next!.Id);
            var options = new BatchOptions(id, false, true, catalog.Relations());
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var resume = new ManualResetEventSlim();
            var timeout = TimeSpan.FromSeconds(30);
            var attempt = Task.Run(() => catalog.UpdateBatchAsync([choice], true, false, default, preparing: () =>
            {
                ready.SetResult();
                if (!resume.Wait(timeout)) throw new TimeoutException();
            }, options: options));
            var expected = items[1].Id;
            try
            {
                await ready.Task.WaitAsync(timeout);
                switch (change)
                {
                    case Change.NewVersion:
                        expected = Assert.Single(await writer.AddArchivesAsync([FileFor("1.2")], default)).Id;
                        break;
                    case Change.Pinned:
                        await writer.PinAsync(choice.File, true);
                        break;
                    case Change.AnotherProfile:
                        var second = await manager.CreateLoadout(installation, "Another profile");
                        await manager.InstallItem(LibraryItem.Load(connection.Db, source), second.LoadoutId);
                        break;
                }
            }
            finally { resume.Set(); }

            await Assert.ThrowsAsync<SelectionChangedException>(() => attempt);
            Assert.True(LibraryFile.Load(connection.Db, source).IsValid());
            int count = change == Change.AnotherProfile ? 2 : 1;
            Assert.Equal(count, LibraryLinkedLoadoutItem.FindByLibraryItem(connection.Db, source).Count);
            Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(connection.Db, items[1].Id));
            if (change == Change.Pinned)
            {
                Assert.True(Assert.Single(await catalog.ReadAsync(id, default), row => row.File.Id == source).File.Pinned);
                var pinned = Assert.Single(await writer.ReadAsync(id, default), row => row.File.Id == source);
                await writer.PinAsync(pinned.File, false);
            }
            var confirmed = Assert.Single(await catalog.ReadAsync(id, default), row => row.File.Id == source);
            Assert.Equal(expected, confirmed.Next!.Id);
            var result = await catalog.UpdateBatchAsync([confirmed], true, false, default, options: options);
            Assert.Equal(count, result.Profiles);
            Assert.Equal(1, result.Removed);
            Assert.False(LibraryFile.Load(connection.Db, source).IsValid());
            Assert.Equal(count, LibraryLinkedLoadoutItem.FindByLibraryItem(connection.Db, expected).Count);
            Assert.DoesNotContain(catalog.Pending(), batch => batch.Profile == id.Value.Value);
        }
        finally { root.Delete(recursive: true); }
    }
}
