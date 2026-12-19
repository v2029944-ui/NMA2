using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class HintReuseTests(AvaloniaApp app)
{
    [Fact]
    public async Task AReactivatedRowCannotOfferCleanupAfterTheFileWasPinned()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Повторный показ");
        var catalog = VersionCatalog.For(services);
        Task<ModRelease[]> Add(string version) => catalog.AddArchivesAsync(
            [VersionCatalogTests.Archive(fixture.Root, "Река", version, "river")], default);
        var item = Assert.Single(await Add("1.0"));
        await Add("1.1");

        await WindowHost.OnUi(async () =>
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var hints = new VersionHints(services, profile.LoadoutId);
            using var row = new CompositeItemModel<EntityId>(item.Id.Value);
            hints.Add(row);
            static VersionHint? Offer(CompositeItemModel<EntityId> target) =>
                target.TryGet<VersionHintComponent>(VersionHintComponent.Key, out var component) ? component.Value.Value : null;
            async Task WaitFor(CompositeItemModel<EntityId> target, string version)
            {
                while (Offer(target)?.Target != version) await Task.Delay(10, deadline.Token);
            }

            using (row.Activate())
            {
                await WaitFor(row, "1.1");
                Assert.False(Offer(row)!.Update);
            }
            await catalog.PinAsync(item, true);
            using var secondActivation = row.Activate();
            Assert.Null(Offer(row));
            await Add("1.2");
            await catalog.PinAsync(item with { Pinned = true }, false);
            await WaitFor(row, "1.2");
            using var lateRow = new CompositeItemModel<EntityId>(item.Id.Value);
            hints.Add(lateRow);
            using var lateActivation = lateRow.Activate();
            await WaitFor(lateRow, "1.2");
            Assert.Equal(Offer(row), Offer(lateRow));
            secondActivation.Dispose();
            await Add("1.3");
            await WaitFor(lateRow, "1.3");
            using var last = row.Activate();
            Assert.NotEqual("1.2", Offer(row)?.Target);
            await WaitFor(row, "1.3");
            Assert.Equal(Offer(row), Offer(lateRow));
        });
    }
}
