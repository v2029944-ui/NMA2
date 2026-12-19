using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

public sealed class CreationTimeTests
{
    [Fact]
    public async Task RawTimestampsMatchTheDatabaseForOldAndCurrentSnapshots()
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var database = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Время");
        var path = VersionCatalogTests.Archive(fixture.Root, "Мост", "1.0", "bridge");
        var file = Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([path], default));
        var installed = await manager.InstallItem(LibraryItem.Load(database.Db, file.Id), profile.LoadoutId);
        var group = installed.LoadoutItemGroup!.Value;
        var original = database.Db;
        using var tx = database.BeginTransaction();
        tx.Add(file.Id.Value, LibraryItem.Name, "Мост с другим названием");
        tx.Add(group.Id, LoadoutItem.Disabled, Null.Instance);
        var changed = await tx.Commit();

        foreach (var db in new[] { original, changed.Db })
        {
            var local = LocalFile.Load(db, file.Id);
            Assert.True(local.IsValid());
            Assert.NotEqual(default, local.RowCreatedAt());
            Assert.Equal(local.GetCreatedAt(), local.RowCreatedAt());
            var library = LibraryItem.Load(db, file.Id);
            Assert.Equal(library.GetCreatedAt(), library.RowCreatedAt());
            var item = LoadoutItem.Load(db, group.Id);
            Assert.Equal(item.GetCreatedAt(), item.RowCreatedAt());
            var missing = LibraryFile.Load(db, EntityId.From(78123546));
            Assert.False(missing.IsValid());
            Assert.Equal(missing.GetCreatedAt(), missing.RowCreatedAt());
        }
    }
}
