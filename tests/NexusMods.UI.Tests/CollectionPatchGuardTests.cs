using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionPatchGuardTests
{
    private const string Relative = "archive/pc/mod/lights.archive";
    private static readonly byte[] Original = Encoding.UTF8.GetBytes("Lights-1.0");
    private static readonly byte[] Patched = Encoding.UTF8.GetBytes("Lights-1.0 with custom fixes");

    private static async Task<(NexusModsCollectionLibraryFile.ReadOnly File, CollectionRevisionMetadata.ReadOnly Revision)>
        Prepare(IServiceProvider services, NmaFixture fixture, bool replicate, bool useOriginal)
    {
        var library = services.GetRequiredService<ILibraryService>();
        var fs = services.GetRequiredService<IFileSystem>();
        var source = await library.AddLocalFile(fs.FromUnsanitizedFullPath(VersionCatalogTests.Archive(fixture.Root, "Lights", "1.0")));
        using var input = new MemoryStream(Original);
        using var output = new MemoryStream(Patched);
        var oldHash = await MultiHasher.HashStream(input);
        var newHash = await MultiHasher.HashStream(output);
        using var patch = new MemoryStream();
        BsDiff.BinaryPatch.Create(Original, Patched, patch);
        var member = new
        {
            name = "Lamp",
            domainName = "cyberpunk2077",
            version = "1.0",
            source = new { type = "browse", md5 = source.AsLibraryFile().Md5.Value, url = "https://www.nexusmods.com/cyberpunk2077" },
            patches = new Dictionary<string, Crc32Value> { [Relative] = oldHash.Crc32 },
            hashes = Enumerable.Repeat(new { path = Relative, md5 = useOriginal ? oldHash.Md5 : newHash.Md5 }, replicate ? 1 : 0),
        };
        var path = Path.Combine(fixture.Root.FullName, "with-patch.zip");
        using (var descriptor = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var manifest = descriptor.CreateEntry("collection.json").Open())
                JsonSerializer.Serialize(manifest, new { info = new { name = "Lamp", domainName = "cyberpunk2077" }, mods = new[] { member } });
            using var delta = descriptor.CreateEntry($"patches/Lamp/{Relative}.diff").Open();
            delta.Write(patch.ToArray());
        }

        var local = await library.AddLocalFile(fs.FromUnsanitizedFullPath(path));
        var slug = CollectionSlug.From("mylabx");
        var number = RevisionNumber.From(1);
        using var tx = services.GetRequiredService<IConnection>().BeginTransaction();
        tx.Add(local.Id, NexusModsCollectionLibraryFile.CollectionSlug, slug);
        tx.Add(local.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, number);
        var result = await tx.Commit();
        var file = NexusModsCollectionLibraryFile.Load(result.Db, local.Id);
        var revision = await services.GetRequiredService<NexusModsLibrary>().GetOrAddCollectionRevision(file, slug, number, default);
        return (file, revision);
    }

    [Fact]
    public async Task ALocalEditKeepsThePatchPendingUntilItsOriginalIsRestored()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var (file, revision) = await Prepare(services, fixture, replicate: false, useOriginal: false);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var download = Assert.Single(required);
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Патч");
        var db = services.GetRequiredService<IConnection>();
        var first = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, required);
        var member = Assert.Single(NexusCollectionItemLoadoutGroup.All(db.Db));
        var child = Assert.Single(member.AsLoadoutItemGroup().Children);
        var target = LoadoutFile.Load(db.Db, child.Id);
        var store = services.GetRequiredService<IFileStore>();
        Assert.Equal(Patched, await store.Load(target.Hash, token: default));
        using var modified = new MemoryStream(Encoding.UTF8.GetBytes("my local edit"));
        var edit = await MultiHasher.HashStream(modified);
        using (var tx = db.BeginTransaction())
        {
            tx.Add(first.Id, NexusCollectionLoadoutGroup.SetupPending, Null.Instance);
            tx.Add(first.Id, LoadoutItem.Disabled, Null.Instance);
            tx.Retract(member.Id, NexusCollectionItemLoadoutGroup.Download, download.Id);
            tx.Retract(member.Id, NexusCollectionItemLoadoutGroup.IsRequired, true);
            tx.Add(member.Id, NexusCollectionItemLoadoutGroup.PendingDownload, download);
            tx.Add(member.Id, LoadoutItem.Disabled, Null.Instance);
            tx.Add(child.Id, LoadoutFile.Hash, edit.XxHash3);
            tx.Add(child.Id, LoadoutFile.Size, edit.Size);
            await tx.Commit();
        }

        var retry = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, required);
        Assert.Equal(first.Id, retry.Id);
        Assert.False(CollectionDownloader.IsFullyInstalled(required, retry.AsCollectionGroup(), db.Db));
        Assert.True(LoadoutItem.Load(db.Db, retry.Id).IsDisabled);
        Assert.True(LoadoutItem.Load(db.Db, member.Id).IsDisabled);
        Assert.Equal(member.Id, Assert.Single(NexusCollectionItemLoadoutGroup.PendingDownload.Find(db.Db, download)));
        Assert.Equal(edit.XxHash3, LoadoutFile.Load(db.Db, child.Id).Hash);

        using var input = new MemoryStream(Original);
        var original = await MultiHasher.HashStream(input);
        using (var tx = db.BeginTransaction())
        {
            tx.Add(child.Id, LoadoutFile.Hash, original.XxHash3);
            tx.Add(child.Id, LoadoutFile.Size, original.Size);
            await tx.Commit();
        }
        var restored = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, required);
        Assert.True(CollectionDownloader.IsFullyInstalled(required, restored.AsCollectionGroup(), db.Db));
        Assert.Equal(member.Id, Assert.Single(NexusCollectionItemLoadoutGroup.All(db.Db)).Id);
        Assert.Equal(Patched, await store.Load(LoadoutFile.Load(db.Db, child.Id).Hash, token: default));
        Assert.Equal(Original, await store.Load(original.XxHash3, token: default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplicationMustActuallyDeployThePatchedBytes(bool useOriginal)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var (file, revision) = await Prepare(services, fixture, replicate: true, useOriginal);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Содержимое");
        var group = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, required);
        var db = services.GetRequiredService<IConnection>().Db;
        Assert.Equal(!useOriginal, CollectionDownloader.IsFullyInstalled(required, group.AsCollectionGroup(), db));
        Assert.Equal(useOriginal, LoadoutItem.Load(db, group.Id).IsDisabled);
        if (useOriginal)
        {
            Assert.Empty(NexusCollectionItemLoadoutGroup.All(db));
            return;
        }
        var member = Assert.Single(NexusCollectionItemLoadoutGroup.All(db));
        var child = Assert.Single(member.AsLoadoutItemGroup().Children);
        var content = LoadoutFile.Load(db, child.Id);
        Assert.Equal(Patched, await services.GetRequiredService<IFileStore>().Load(content.Hash, token: default));
    }
}
