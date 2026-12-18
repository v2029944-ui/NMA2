using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionRemovalTests
{
    [Fact]
    public async Task ASecondConfirmationCannotRemoveTheLastEditableCollectionFromOneProfile()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var game = NmaFixture.Game(services);
        var profile = await manager.CreateLoadout(game, "Основной профиль");
        var first = Assert.Single(CollectionGroup.All(connection.Db));
        var added = await CollectionCreator.CreateNewCollectionGroup(connection, profile.LoadoutId, "Дополнительная");
        var other = await manager.CreateLoadout(game, "Другой профиль");
        Assert.NotEqual(profile.LoadoutId, other.LoadoutId);
        Assert.Equal(3, CollectionGroup.All(connection.Db).Count);

        await manager.RemoveCollection(added.CollectionGroupId);
        var before = connection.Db;
        Assert.Equal(2, CollectionGroup.All(before).Count);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => manager.RemoveCollection(first.CollectionGroupId).AsTask());

        Assert.Equal(before.BasisTxId, connection.Db.BasisTxId);
        Assert.True(CollectionGroup.Load(connection.Db, first.CollectionGroupId).IsValid());
        Assert.Equal(2, CollectionGroup.All(connection.Db).Count);
    }

    [Fact]
    public async Task RacingConfirmationsLeaveExactlyOneCollectionInTheProfile()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Одновременное удаление");
        var first = Assert.Single(CollectionGroup.All(connection.Db));
        var second = await CollectionCreator.CreateNewCollectionGroup(connection, profile.LoadoutId, "Дополнительная");

        var results = await Task.WhenAll(
            Record.ExceptionAsync(() => manager.RemoveCollection(first.CollectionGroupId).AsTask()),
            Record.ExceptionAsync(() => manager.RemoveCollection(second.CollectionGroupId).AsTask()));

        Assert.Single(results, result => result is null);
        Assert.Single(results, result => result is InvalidOperationException);
        var remaining = Assert.Single(CollectionGroup.All(connection.Db));
        Assert.Contains(remaining.CollectionGroupId, new[] { first.CollectionGroupId, second.CollectionGroupId });
        Assert.False(remaining.IsReadOnly);
    }
}
