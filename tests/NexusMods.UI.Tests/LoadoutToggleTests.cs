using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Pages;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Sdk.Library;
using R3;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class LoadoutToggleTests
{
    [Fact]
    public async Task ACollectionAffectsOnlyItsChildrenAndNeverOverridesTheirOwnFlags()
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var connection = services.GetRequiredService<IConnection>();
        var installation = NmaFixture.Game(services);
        var first = (await manager.CreateLoadout(installation, "A")).LoadoutId;
        var other = (await manager.CreateLoadout(installation, "B")).LoadoutId;
        var path = VersionCatalogTests.Archive(fixture.Root, "State", "1.0", "state");
        var row = Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([path], default));
        await manager.InstallItem(LibraryItem.Load(connection.Db, row.Id), first);
        await manager.InstallItem(LibraryItem.Load(connection.Db, row.Id), other);
        var uses = LibraryLinkedLoadoutItem.FindByLibraryItem(connection.Db, row.Id).Select(x => x.AsLoadoutItem()).ToArray();
        var child = uses.Single(link => link.LoadoutId == first);
        var unrelated = uses.Single(link => link.LoadoutId == other);
        var index = new LoadoutToggleIndex(connection);
        var enabled = new List<bool?>();
        var parentDisabled = new List<bool>();
        var otherEnabled = new List<bool?>();
        using var a = index.Enabled(child).Subscribe(enabled.Add);
        using var b = index.Disabled(child.ParentId).Subscribe(parentDisabled.Add);
        using var c = index.Enabled(unrelated).Subscribe(otherEnabled.Add);
        var managerStatus = services.GetRequiredService<IDiagnosticManager>();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = 0;
        using var status = managerStatus.ObserveCheck(first).Subscribe(result =>
        {
            if (result.Status == DiagnosticStatus.Waiting) Interlocked.Increment(ref waiting);
            if (result.Status == DiagnosticStatus.Succeeded) ready.TrySetResult();
        });
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var previous = Volatile.Read(ref waiting);

        async Task Change(EntityId id, bool disabled)
        {
            using var tx = connection.BeginTransaction();
            if (disabled) tx.Add(id, LoadoutItem.Disabled, Null.Instance);
            else tx.Retract(id, LoadoutItem.Disabled, Null.Instance);
            await tx.Commit();
        }

        await Change(unrelated.Id, true);
        Assert.Equal(previous, Volatile.Read(ref waiting));
        await Change(child.ParentId, true);
        Assert.True(Volatile.Read(ref waiting) > previous);
        await Change(child.Id, true);
        await Change(child.ParentId, false);
        Assert.Equal(new bool?[] { true, false }, enabled);
        await Change(child.Id, false);
        Assert.Equal(new bool?[] { true, false, true }, enabled);
        Assert.Equal(new[] { false, true, false }, parentDisabled);
        Assert.Equal(new bool?[] { true, false }, otherEnabled);
    }
}
