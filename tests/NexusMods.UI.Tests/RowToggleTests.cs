using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Avalonia.Threading;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.App.UI.Workbench;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Sdk.Library;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class RowToggleTests(AvaloniaApp app)
{
    [Fact]
    public async Task CollectionAndModSwitchesFollowTheDatabaseAcrossReactivation()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var connection = services.GetRequiredService<IConnection>();
        var profile = (await manager.CreateLoadout(NmaFixture.Game(services), "Toggle")).LoadoutId;
        var path = VersionCatalogTests.Archive(fixture.Root, "Toggle", "1.0", "toggle");
        var archive = Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([path], default));
        await manager.InstallItem(LibraryItem.Load(connection.Db, archive.Id), profile);
        var item = LibraryLinkedLoadoutItem.FindByLibraryItem(connection.Db, archive.Id)
            .Select(link => link.AsLoadoutItem()).Single(link => link.LoadoutId == profile);

        async Task ChangeAsync(EntityId id, bool disabled)
        {
            using var tx = connection.BeginTransaction();
            if (disabled) tx.Add(id, LoadoutItem.Disabled, Null.Instance);
            else tx.Retract(id, LoadoutItem.Disabled, Null.Instance);
            await tx.Commit();
        }

        var provider = new LocalFileDataProvider(services);
        var filter = new LoadoutFilter { LoadoutId = profile, CollectionGroupId = default };
        var model = await provider.ObserveLoadoutItems(filter)
            .QueryWhenChanged(q => q.Items.SingleOrDefault(row => row.Key == archive.Id.Value))
            .Where(row => row is not null).Select(row => row!)
            .FirstAsync().ToTask().WaitAsync(TimeSpan.FromSeconds(25));

        await WindowHost.OnUi(async () =>
        {
            using var row = model;
            var toggle = row.Get<LoadoutComponents.EnabledStateToggle>(LoadoutColumns.EnabledState.EnabledStateToggleComponentKey);
            var parentKey = LoadoutColumns.EnabledState.ParentCollectionDisabledComponentKey;
            async Task ExpectAsync(bool enabled, bool collectionDisabled)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                while (toggle.Value.Value != enabled || row.Components.ContainsKey(parentKey) != collectionDisabled)
                    await Task.Delay(10, timeout.Token);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(enabled, toggle.Value.Value);
                Assert.Equal(collectionDisabled, row.TryGet<LoadoutComponents.ParentCollectionDisabled>(parentKey, out _));
            }

            using (row.Activate())
            {
                await ExpectAsync(true, false);
                await ChangeAsync(item.ParentId, true);
                await ExpectAsync(false, true);
                await ChangeAsync(item.Id, true);
                await ChangeAsync(item.ParentId, false);
                await ExpectAsync(false, false);
            }

            Assert.False(row.IsActivated);
            await ChangeAsync(item.Id, false);
            using (row.Activate())
            {
                await ExpectAsync(true, false);
                await ChangeAsync(item.ParentId, true);
                await ExpectAsync(false, true);
                await ChangeAsync(item.ParentId, false);
                await ExpectAsync(true, false);
            }
        });
    }
}
