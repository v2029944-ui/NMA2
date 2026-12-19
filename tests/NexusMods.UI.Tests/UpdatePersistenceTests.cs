using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Features.Updates;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class UpdatePersistenceTests
{
    [Fact]
    public async Task RocksDbReopenPreservesQueueHistoryLinksPinsAndRollbackContent()
    {
        var folder = $"NMA2-Restart-{Guid.NewGuid():N}";
        var path = FileSystem.Shared.GetKnownPath(KnownPath.EntryDirectory).Combine(folder);
        var data = Directory.CreateDirectory(path.ToString());
        // Test game paths are regenerated on restart. A store installation has a stable ID across moves.
        ServiceProvider Open(GameStore? store = null)
        {
            var provider = Startup.AddTestServices(new ServiceCollection().AddLogging(), folder, inMemory: false,
                store ?? GameStore.Steam).BuildServiceProvider();
            var stub = provider.GetServices<IGameLocator>().OfType<UniversalStubbedGameLocator<Cyberpunk2077Game>>().Single();
            stub.LocatorIds = [LocatorId.From("1091500")];
            return provider;
        }
        try
        {
            LoadoutId profile;
            Guid receipt, ticket;
            ModRelease[] files;
            await using (var service = Open())
            {
                var game = service.GetRequiredService<IGameRegistry>().LocateGameInstallations()
                    .Single(x => x.LocatorResult.Locator is UniversalStubbedGameLocator<Cyberpunk2077Game>);
                var manager = service.GetRequiredService<ILoadoutManager>();
                var conn = service.GetRequiredService<IConnection>();
                var catalog = new VersionCatalog(service);
                profile = (await manager.CreateLoadout(game, "Профиль на диске")).LoadoutId;
                files = await catalog.AddArchivesAsync([
                    VersionCatalogTests.Archive(data, "City", "1.0", "city"),
                    VersionCatalogTests.Archive(data, "City", "1.1", "city"),
                    VersionCatalogTests.Archive(data, "City RU", "1.0", "russian"),
                    VersionCatalogTests.Archive(data, "После дождя", "2.1.0", "rain"),
                ], default);
                foreach (var index in new[] { 0, 2, 3 })
                    await manager.InstallItem(LibraryItem.Load(conn.Db, files[index].Id), profile);
                await catalog.PinAsync(files[2], true);
                await catalog.RelateAsync(files[0], files[2], RelationKind.Translation, FollowRule.Notify);
                var plan = await catalog.ReadAsync(profile, default);
                await catalog.UpdateBatchAsync([plan.Single(c => c.File.Id == files[0].Id)], true, false, default,
                    options: new BatchOptions(profile, true, true, catalog.Relations()));
                receipt = catalog.History().Single().Id;
                var login = service.GetRequiredService<LoginManager>();
                await login.ConnectPersonalAsync("preview-only", false);
                var page = await catalog.LookupAsync(profile, "95422", default);
                await catalog.BindPageAsync(files[3], profile, page.Files.Single(f => f.Number == 954220));
                plan = await catalog.ReadAsync(profile, default);
                var download = plan.Single(c => c.File.Id == files[3].Id);
                await FluentActions.Awaiting(() => catalog.UpdateBatchAsync([download], true, false, default,
                        (_, _, _, _) => throw new OperationCanceledException(), options: new BatchOptions(profile, true, true, catalog.Relations())))
                    .Should().ThrowAsync<OperationCanceledException>();
                ticket = catalog.Pending().Single().Id;
            }

            Directory.Exists(Path.Combine(data.FullName, "MnemonicDB.rocksdb")).Should().BeTrue();
            await using (var missing = Open(GameStore.ManuallyAdded))
            {
                var catalog = new VersionCatalog(missing);
                var filesWithoutGame = await catalog.ReadAsync(profile, default);
                filesWithoutGame.Single(r => r.File.Id == files[1].Id).File.IsLocked(profile).Should().BeTrue();
                catalog.CanUndo(catalog.History().Single()).Should().BeFalse();
                await missing.GetRequiredService<LoginManager>().ConnectPersonalAsync("preview-only", false);
                await FluentActions.Awaiting(() => catalog.ResumePlanAsync(catalog.Pending().Single(), default))
                    .Should().ThrowAsync<InvalidOperationException>();
            }
            await using (var service = Open())
            {
                var catalog = new VersionCatalog(service);
                var queue = catalog.Pending().Single();
                queue.Id.Should().Be(ticket);
                await FluentActions.Awaiting(() => catalog.ResumePlanAsync(queue, default)).Should().ThrowAsync<UnauthorizedAccessException>();
                await FluentActions.Awaiting(() => catalog.ResumePlanAsync(queue with { Account = null }, default))
                    .Should().ThrowAsync<UnauthorizedAccessException>();
                await service.GetRequiredService<LoginManager>().ConnectPersonalAsync("preview-only", false);
                var resume = (await catalog.ResumePlanAsync(queue, default)).Single();
                resume.File.ManualFileNumber.Should().Be(954220);
                resume.NextVersion.Should().Be("2.3.0");
                await catalog.DiscardAsync(ticket);
                var rows = await catalog.ReadAsync(profile, default);
                rows.Single(r => r.File.Id == files[2].Id).File.Pinned.Should().BeTrue();
                rows.Should().NotContain(r => r.File.Id == files[0].Id);
                catalog.Relations().Single().Primary.Should().Be(files[1].Key);
                catalog.CanUndo(catalog.History().Single()).Should().BeTrue();
                await catalog.UndoAsync(receipt, default);
            }

            await using (var service = Open())
            {
                var catalog = new VersionCatalog(service);
                catalog.Pending().Should().BeEmpty();
                catalog.History().Single().Undone.Should().NotBeNull();
                catalog.Relations().Single().Primary.Should().Be(files[0].Key);
                var rows = await catalog.ReadAsync(profile, default);
                rows.Single(r => r.File.Id == files[0].Id).File.IsInstalled(profile).Should().BeTrue();
                rows.Single(r => r.File.Id == files[1].Id).File.IsInstalled(profile).Should().BeFalse();
            }
        }
        finally { data.Delete(recursive: true); }
    }
}
