using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Loadouts;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.Features.Updates;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewSharedArchiveGuardTests
{
    [Theory]
    [InlineData("Pin")]
    [InlineData("Library")]
    [InlineData("Batch")]
    public async Task SharedVersionKeepsBothOwnersAndRejectsAStaleMixedCommand(string command)
    {
        await using var lab = new PreviewActionFixture();
        var db = lab.Connection;
        var catalog = VersionCatalog.For(lab.Services);
        var first = await lab.Manager.CreateLoadout(lab.Game, "ordinary");
        var second = await lab.Manager.CreateLoadout(lab.Game, "former");
        var ordinary = await lab.Archive("Ordinary");
        await lab.Archive("Ordinary", "2.0");
        var shared = await lab.Archive("Shared");
        await lab.Archive("Shared", "2.0");
        var independent = await lab.Install(first.LoadoutId, ordinary);
        var activeLink = await lab.Install(first.LoadoutId, shared);
        var formerLink = await lab.Install(second.LoadoutId, shared);

        var choices = await catalog.ReadAsync(null, default);
        var local = Assert.Single(choices, row => row.File.Id.Value == ordinary.Id);
        var mixed = Assert.Single(choices, row => row.File.Id.Value == shared.Id);
        Assert.True(local.HasUpdate);
        Assert.True(mixed.HasUpdate);
        Assert.False(mixed.File.IsReadOnly);
        Assert.Equal(2, mixed.File.Uses.Count);
        var former = await lab.Retire(second.LoadoutId);
        var before = db.Db;
        var store = lab.Services.GetRequiredService<IFileStore>();
        var hash = Assert.Single(LibraryArchive.Load(before, shared.Id).Children).AsLibraryFile().Hash;
        var content = await store.Load(hash, token: default);
        lab.Collector.ClearReceivedCalls();

        async Task CheckBothOwners(LoadoutId? selected)
        {
            var rows = await catalog.ReadAsync(selected, default);
            var current = Assert.Single(rows, row => row.File.Id.Value == shared.Id);
            Assert.True(current.File.IsReadOnly);
            Assert.True(current.File.Available);
            Assert.False(current.HasUpdate);
            Assert.False(current.CanClean);
            Assert.Equal(2, current.File.Uses.Count);
            var blocked = Assert.Single(current.File.Uses, use => use.Profile == former.LoadoutId);
            Assert.True(blocked.Locked);
            Assert.Equal(PreviewActionFixture.ProtectedGame, blocked.Game);
            Assert.Equal(formerLink.LoadoutItemGroupId, blocked.Group);
            var available = Assert.Single(current.File.Uses, use => use.Profile == first.LoadoutId);
            Assert.Equal(lab.Game.Game.GameId, available.Game);
            Assert.Equal(activeLink.LoadoutItemGroupId, available.Group);
            var unaffected = Assert.Single(rows, row => row.File.Id.Value == ordinary.Id);
            Assert.False(unaffected.File.IsReadOnly);
            Assert.True(unaffected.HasUpdate);
        }

        await CheckBothOwners(null);
        await CheckBothOwners(first.LoadoutId);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(async () =>
        {
            switch (command)
            {
                case "Pin":
                    await catalog.PinAsync(mixed.File, true);
                    break;
                case "Library":
                    await lab.Library.RemoveLibraryItems([LibraryItem.Load(before, ordinary.Id), LibraryItem.Load(before, shared.Id)],
                        GarbageCollectorRunMode.DoNotRun);
                    break;
                case "Batch":
                    await catalog.UpdateBatchAsync([local, mixed], removeOld: true, checkpoints: true, token: default);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(command));
            }
        });

        var after = db.Db;
        Assert.Equal(before.BasisTxId, after.BasisTxId);
        Assert.Empty(catalog.Pending());
        Assert.Empty(lab.Collector.ReceivedCalls());
        Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(after, ordinary.Id));
        Assert.Equal(2, LibraryLinkedLoadoutItem.FindByLibraryItem(after, shared.Id).Count);
        Assert.Equal(content, await store.Load(hash, token: default));
        Assert.False(LoadoutItem.Load(after, independent.Id).IsDisabled);
        await LoadoutViewModel.HandleToggleItemEnabledState([independent.AsLoadoutItem().LoadoutItemId], db);
        Assert.True(LoadoutItem.Load(db.Db, independent.Id).IsDisabled);
        Assert.False(LoadoutItem.Load(db.Db, formerLink.Id).IsDisabled);
    }
}
