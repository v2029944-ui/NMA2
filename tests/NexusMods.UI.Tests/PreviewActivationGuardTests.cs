using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.Collections;
using NexusMods.Sdk.Loadouts;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewActivationGuardTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnablingAndDisablingACollectionRechecksTheSavedProfile(bool enable)
    {
        await using var lab = new PreviewActionFixture();
        var profile = await lab.Manager.CreateLoadout(lab.Game, "before");
        var db = lab.Connection;
        var created = await CollectionCreator.CreateNewCollectionGroup(db, profile.LoadoutId, "custom");
        Task Change(bool enabled) =>
            LoadoutViewModel.SetCollectionEnabledAsync(db, created.CollectionGroupId, profile.LoadoutId, enabled);
        bool Disabled() => LoadoutItem.Load(db.Db, created.Id).IsDisabled;

        Assert.False(Disabled());
        await Change(false);
        Assert.True(Disabled());
        await Change(true);
        Assert.False(Disabled());
        if (enable) await Change(false);
        Assert.Equal(enable, Disabled());

        await lab.Retire(profile.LoadoutId);
        var before = db.Db;
        lab.Collector.ClearReceivedCalls();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Change(enable));
        Assert.Equal(before.BasisTxId, db.Db.BasisTxId);
        Assert.Equal(enable, Disabled());
        Assert.Empty(lab.Collector.ReceivedCalls());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASelectionContainingAProtectedItemFailsBeforeTheFirstChange(bool protectedFirst)
    {
        await using var lab = new PreviewActionFixture();
        var active = await lab.Manager.CreateLoadout(lab.Game, "ordinary");
        var former = await lab.Manager.CreateLoadout(lab.Game, "former");
        var a = await lab.Install(active.LoadoutId, await lab.Archive("Ordinary"));
        var b = await lab.Install(former.LoadoutId, await lab.Archive("Former"));
        var first = a.AsLoadoutItem().LoadoutItemId;
        var second = b.AsLoadoutItem().LoadoutItemId;
        var db = lab.Connection;
        Task Toggle(params LoadoutItemId[] ids) => LoadoutViewModel.HandleToggleItemEnabledState(ids, db);

        foreach (var id in new[] { first, second })
        {
            await Toggle(id);
            Assert.True(LoadoutItem.Load(db.Db, id).IsDisabled);
            await Toggle(id);
            Assert.False(LoadoutItem.Load(db.Db, id).IsDisabled);
        }

        await lab.Retire(former.LoadoutId);
        var before = db.Db;
        lab.Collector.ClearReceivedCalls();
        await Assert.ThrowsAsync<InvalidOperationException>(() => protectedFirst ? Toggle(second, first) : Toggle(first, second));
        Assert.Equal(before.BasisTxId, db.Db.BasisTxId);
        Assert.False(LoadoutItem.Load(db.Db, first).IsDisabled);
        Assert.False(LoadoutItem.Load(db.Db, second).IsDisabled);
        Assert.Empty(lab.Collector.ReceivedCalls());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SynchronizationRefusesBeforeAccessingAnUnavailableInstallation(bool reviewed)
    {
        await using var lab = new PreviewActionFixture();
        var profile = await lab.Manager.CreateLoadout(lab.Game, "synthetic-profile-marker");
        var synchronizer = lab.Services.GetRequiredService<ISynchronizerService>();
        var review = Assert.IsAssignableFrom<IReviewedOrderService>(synchronizer);
        var former = await lab.Retire(profile.LoadoutId);
        var before = lab.Connection.Db;
        var calls = 0;
        lab.Collector.ClearReceivedCalls();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            if (!reviewed)
            {
                await synchronizer.Synchronize(profile.LoadoutId);
                return;
            }

            await review.SynchronizeReviewedAsync(profile.LoadoutId, _ =>
            {
                calls++;
                return Task.FromResult(true);
            });
        });

        Assert.DoesNotContain(former.Name, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(former.Installation.Path, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(former.Installation.Name, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, calls);
        Assert.Equal(before.BasisTxId, lab.Connection.Db.BasisTxId);
        Assert.Empty(lab.Collector.ReceivedCalls());
    }
}
