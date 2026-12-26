using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewDescriptorReferenceTests
{
    [Theory]
    [InlineData("parent", false)]
    [InlineData("installed", false)]
    [InlineData("installed", true)]
    [InlineData("member", true)]
    [InlineData("container", true)]
    public async Task DirectRemovalCannotOrphanACollectionDescriptor(string route, bool retire)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var library = services.GetRequiredService<ILibraryService>();
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Target");
        var (descriptor, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var items = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var group = await InstallCollectionJob.Create(services, profile.LoadoutId, descriptor, revision, route == "parent" ? [] : items);
        var db = connection.Db;
        var members = db.Datoms(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, descriptor.Id)
            .Select(link => link.E).OrderBy(id => id.Value).ToArray();
        Assert.Equal(route == "parent" ? 0 : items.Length, members.Length);
        var parentSource = descriptor.Id;
        var memberSource = descriptor.Id;
        var removal = descriptor.Id;
        if (route is "member" or "container")
        {
            // Register a second copy of the same descriptor as a genuine nested ZIP.
            var path = Path.Combine(fixture.Root.FullName, "container.zip");
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                zip.CreateEntryFromFile(Path.Combine(fixture.Root.FullName, "bundle.zip"), "nested.zip");
            var outer = await library.AddLocalFile(services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path));
            parentSource = Assert.Single(LibraryArchive.Load(connection.Db, outer.Id).Children).Id;
            Assert.NotEqual(descriptor.Id, parentSource);
            Assert.True(LibraryArchive.Load(connection.Db, parentSource).IsValid());
            using var links = connection.BeginTransaction();
            links.Add(parentSource, NexusModsCollectionLibraryFile.CollectionSlug, descriptor.CollectionSlug);
            links.Add(parentSource, NexusModsCollectionLibraryFile.CollectionRevisionNumber, descriptor.CollectionRevisionNumber);
            links.Add(group.Id, NexusCollectionLoadoutGroup.LibraryFile, parentSource);
            // For the member case only the bundled groups still use the original.
            if (route == "container")
            {
                removal = outer.Id;
                memberSource = parentSource;
                foreach (var member in members) links.Add(member, NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, memberSource);
            }
            await links.Commit();
        }

        if (retire)
        {
            using var tx = connection.BeginTransaction();
            var unavailable = new GameInstallMetadata.New(tx)
            {
                GameId = PreviewActionFixture.ProtectedNexusId,
                Store = GameStore.ManuallyAdded,
                Path = Path.Combine(fixture.Root.FullName, "absent"),
                Name = "Unavailable",
            };
            tx.Add(profile.Id, Loadout.Installation, unavailable.Id);
            await tx.Commit();
        }

        var before = connection.Db;
        Assert.Equal(!retire, services.GetRequiredService<IGameRegistry>().TryGetGameInstallation(Loadout.Load(before, profile.Id), out _));
        var selected = LibraryItem.Load(before, removal);
        Assert.True(selected.IsValid());
        Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(before, removal));
        Assert.Equal(parentSource, NexusCollectionLoadoutGroup.Load(before, group.Id).LibraryFile.Id);
        Assert.True(NexusModsCollectionLibraryFile.Load(before, parentSource).IsValid());
        Assert.Equal(members, before.Datoms(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, memberSource)
            .Select(link => link.E).OrderBy(id => id.Value).ToArray());
        var entry = LibraryArchive.Load(before, memberSource).Children.First().AsLibraryFile();
        var store = services.GetRequiredService<IFileStore>();
        var contents = await store.Load(entry.Hash, default);
        Assert.NotEmpty(contents);

        var first = await Record.ExceptionAsync(() => library.RemoveLibraryItems([selected], GarbageCollectorRunMode.DoNotRun));
        var firstResult = connection.Db;
        var second = await Record.ExceptionAsync(() => library.RemoveLibraryItems([selected], GarbageCollectorRunMode.DoNotRun));
        var secondResult = connection.Db;
        var saved = await store.Load(entry.Hash, default);
        Assert.Multiple(
            () => Assert.Equal(UiText.GameChangesUnavailable, Assert.IsType<InvalidOperationException>(first).Message),
            () => Assert.Equal(UiText.GameChangesUnavailable, Assert.IsType<InvalidOperationException>(second).Message),
            () => Assert.Equal(before.BasisTxId, firstResult.BasisTxId),
            () => Assert.Equal(before.BasisTxId, secondResult.BasisTxId),
            () => Assert.True(LibraryItem.Load(secondResult, removal).IsValid()),
            () => Assert.True(NexusCollectionLoadoutGroup.Load(secondResult, group.Id).IsValid()),
            () => Assert.True(NexusModsCollectionLibraryFile.Load(secondResult, memberSource).IsValid()),
            () => Assert.Equal(members, secondResult.Datoms(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, memberSource)
                .Select(link => link.E).OrderBy(id => id.Value).ToArray()),
            () => Assert.Equal(contents, saved));
        Assert.Equal(parentSource, NexusCollectionLoadoutGroup.Load(secondResult, group.Id).LibraryFile.Id);
        Assert.Equal(entry.Hash, LibraryFile.Load(secondResult, entry.Id).Hash);
        Assert.Equal(group.Id, CollectionDownloader.GetCollectionGroup(revision, profile.LoadoutId, secondResult).Value.Id);
    }

    [Fact]
    public async Task OrdinaryDescriptorCanBeRemovedAfterTheCollectionIsUninstalled()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Target");
        var (descriptor, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var items = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var installed = await InstallCollectionJob.Create(services, profile.LoadoutId, descriptor, revision, items);
        Assert.True(CollectionDownloader.IsFullyInstalled(items, installed.AsCollectionGroup(), connection.Db));
        await services.GetRequiredService<CollectionDownloader>().DeleteCollectionLoadoutGroup(revision, default);
        var detached = connection.Db;
        Assert.False(CollectionDownloader.GetCollectionGroup(revision, profile.LoadoutId, detached).HasValue);
        Assert.Empty(detached.Datoms(NexusCollectionLoadoutGroup.LibraryFile, descriptor.Id));
        Assert.Empty(detached.Datoms(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile, descriptor.Id));
        var item = LibraryItem.Load(detached, descriptor.Id);
        Assert.True(item.IsValid());
        await services.GetRequiredService<ILibraryService>().RemoveLibraryItems([item], GarbageCollectorRunMode.DoNotRun);
        Assert.False(LibraryItem.Load(connection.Db, descriptor.Id).IsValid());
        Assert.True(Loadout.Load(connection.Db, profile.Id).IsValid());
    }
}
