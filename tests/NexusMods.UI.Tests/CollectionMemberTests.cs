using System.IO.Compression;
using System.Reactive.Linq;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

public sealed class CollectionMemberTests
{
    private static async Task<(LocalFile.ReadOnly Entry, NexusModsCollectionLibraryFile.ReadOnly File,
        CollectionRevisionMetadata.ReadOnly Revision)> PrepareAsync(NmaFixture fixture, IServiceProvider provider)
    {
        var db = provider.GetRequiredService<IConnection>();
        var fs = provider.GetRequiredService<IFileSystem>();
        var library = provider.GetRequiredService<ILibraryService>();
        var zip = VersionCatalogTests.Archive(fixture.Root, "Цвета", "1.0");
        var entry = await library.AddLocalFile(fs.FromUnsanitizedFullPath(zip));
        var hash = entry.AsLibraryFile().Md5.Value;

        // The same archive can be used twice, e.g. with two different FOMOD choices.
        var source = new { type = "browse", md5 = hash, url = "https://www.nexusmods.com/cyberpunk2077" };
        var manifest = new
        {
            info = new { name = "Две записи", domainName = "cyberpunk2077" },
            mods = new[]
            {
                new { name = "Основа", version = "1.0", domainName = "cyberpunk2077", optional = false, source },
                new { name = "Дополнение", version = "1.0", domainName = "cyberpunk2077", optional = true, source },
            },
        };
        var path = Path.Combine(fixture.Root.FullName, "two.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var descriptor = archive.CreateEntry("collection.json").Open())
            JsonSerializer.Serialize(descriptor, manifest);

        var imported = await library.AddLocalFile(fs.FromUnsanitizedFullPath(path));
        var slug = CollectionSlug.From("mylabx");
        var number = RevisionNumber.From(1);
        using var tx = db.BeginTransaction();
        tx.Add(imported.Id, NexusModsCollectionLibraryFile.CollectionSlug, slug);
        tx.Add(imported.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, number);
        var result = await tx.Commit();
        var file = NexusModsCollectionLibraryFile.Load(result.Db, imported.Id);
        var api = provider.GetRequiredService<NexusModsLibrary>();
        var revision = await api.GetOrAddCollectionRevision(file, slug, number, default);
        return (entry, file, revision);
    }

    [Fact]
    public async Task TheLinkAndItsCollectionIdentityAreVisibleInTheSameCommit()
    {
        using var fixture = new NmaFixture();
        await using var provider = CollectionRepeatTests.ServicesFor(fixture);
        var db = provider.GetRequiredService<IConnection>();
        var profile = await provider.GetRequiredService<ILoadoutManager>()
            .CreateLoadout(NmaFixture.Game(provider), "Целостность группы");
        var (entry, file, revision) = await PrepareAsync(fixture, provider);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var group = await InstallCollectionJob.Create(provider, profile.LoadoutId, file, revision, required);
        var snapshot = db.Db;
        var member = Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(snapshot, entry.Id));
        Assert.Equal(group.Id, LoadoutItem.Load(snapshot, member.Id).Parent.Id);
        Assert.Equal(required[0].Id, NexusCollectionItemLoadoutGroup.Load(snapshot, member.Id).Download.Id);

        var fields = snapshot.Get(member.Id);
        var cache = snapshot.AttributeCache;
        TxId Written(IAttribute attribute) => fields.Single(d => d.A == cache.GetAttributeId(attribute.Id)).T;
        var created = Written(LibraryLinkedLoadoutItem.LibraryItem);
        Assert.Equal(created, Written(NexusCollectionItemLoadoutGroup.Download));
        Assert.Equal(created, Written(NexusCollectionItemLoadoutGroup.IsRequired));
        Assert.Equal(created, Written(LoadoutItem.Name));
        Assert.Equal(created, Written(LoadoutItem.Parent));
    }

    [Fact]
    public async Task RequiredAndOptionalEntriesCanUseDifferentInstructionsForTheSameLibraryArchive()
    {
        using var fixture = new NmaFixture();
        await using var provider = CollectionRepeatTests.ServicesFor(fixture);
        var db = provider.GetRequiredService<IConnection>();
        var manager = provider.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(provider), "Две записи");
        var (entry, file, revision) = await PrepareAsync(fixture, provider);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var optional = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Optional);
        Assert.Single(required);
        Assert.Single(optional);
        Assert.True(CollectionDownloader.IsFullyDownloaded(required, db.Db));
        Assert.True(CollectionDownloader.IsFullyDownloaded(optional, db.Db));

        var first = await InstallCollectionJob.Create(provider, profile.LoadoutId, file, revision, required);
        Assert.True(CollectionDownloader.IsFullyInstalled(required, first.AsCollectionGroup(), db.Db));
        Assert.False(CollectionDownloader.IsFullyInstalled(optional, first.AsCollectionGroup(), db.Db));
        var member = Assert.Single(NexusCollectionItemLoadoutGroup.All(db.Db));
        Assert.Equal(required[0].Id, member.Download.Id);
        Assert.True(member.IsRequired);
        Assert.Equal("Основа", LoadoutItem.Load(db.Db, member.Id).Name);
        Assert.Single(member.AsLoadoutItemGroup().Children);

        var downloader = provider.GetRequiredService<CollectionDownloader>();
        var groups = downloader.GetCollectionGroupObservable(revision, profile.LoadoutId);
        var seen = new System.Collections.Concurrent.ConcurrentQueue<bool>();
        using var visibility = downloader.IsCollectionInstalledObservable(revision, groups, CollectionDownloader.ItemType.Optional)
            .Subscribe(seen.Enqueue);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var second = await InstallCollectionJob.Create(provider, profile.LoadoutId, file, revision, optional);
        Assert.Equal(first.Id, second.Id);
        Assert.True(CollectionDownloader.IsFullyInstalled(optional, second.AsCollectionGroup(), db.Db));
        while (!seen.Contains(true)) await Task.Delay(10, timeout.Token);
        var installed = NexusCollectionItemLoadoutGroup.All(db.Db).ToArray();
        Assert.Equal(2, installed.Length);
        var extra = Assert.Single(installed, row => row.IsOptional);
        Assert.Equal(optional[0].Id, extra.Download.Id);
        Assert.Equal("Дополнение", LoadoutItem.Load(db.Db, extra.Id).Name);
        Assert.Single(extra.AsLoadoutItemGroup().Children);
        await InstallCollectionJob.Create(provider, profile.LoadoutId, file, revision, [.. required, .. optional]);
        Assert.Equal(installed.Select(x => x.Id).Order(),
            NexusCollectionItemLoadoutGroup.All(db.Db).Select(x => x.Id).Order());
        Assert.Equal(2, LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, entry.Id).Count());
    }
}
