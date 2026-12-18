using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

public sealed class InstallerIdentityTests
{
    [Fact]
    public async Task TheNextTransactionAttachesMetadataToTheCommittedGroup()
    {
        using var fixture = new NmaFixture();
        await using var provider = Startup.AddTestServices(new ServiceCollection().AddLogging(),
            $"{fixture.Root.Name}/NMA2", inMemory: false, GameStore.Steam).BuildServiceProvider();
        provider.GetServices<IGameLocator>().OfType<UniversalStubbedGameLocator<Cyberpunk2077Game>>().Single()
            .LocatorIds = [LocatorId.From("1091500")];
        var connection = provider.GetRequiredService<IConnection>();
        var manager = provider.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(provider), "Отдельный установщик");
        var group = await manager.InstallItemWrapper(profile.LoadoutId, tx =>
        {
            _ = new LoadoutItemGroup.New(tx, out var id)
            {
                IsGroup = true,
                LoadoutItem = new LoadoutItem.New(tx, id)
                {
                    LoadoutId = profile.LoadoutId,
                    Name = "Мод",
                },
            };
            return Task.FromResult(LoadoutItemGroupId.From(id.Value));
        });

        Assert.True(group.IsValid());
        Assert.Equal("Мод", group.AsLoadoutItem().Name);
        var priority = Assert.Single(LoadoutItemGroupPriority.FindByTarget(connection.Db, group.Id));
        using var next = connection.BeginTransaction();
        next.Add(group.Id, LoadoutItem.Name, "Новое имя");
        var committed = await next.Commit();
        var updated = LoadoutItem.Load(committed.Db, group.Id);
        Assert.Equal("Новое имя", updated.Name);
        Assert.Equal(profile.LoadoutId, updated.LoadoutId);
        Assert.Equal(priority.Id, Assert.Single(LoadoutItemGroupPriority.FindByTarget(committed.Db, group.Id)).Id);
    }
}
