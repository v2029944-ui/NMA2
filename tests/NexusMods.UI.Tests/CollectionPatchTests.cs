using System.IO.Compression;
using System.Text;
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
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

public sealed class CollectionPatchTests
{
    [Fact]
    public async Task AnInterruptedFilePatchResumesOnTheSameMemberWithoutPublishingTheOriginalAsInstalled()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var db = services.GetRequiredService<IConnection>();
        var fs = services.GetRequiredService<IFileSystem>();
        var library = services.GetRequiredService<ILibraryService>();
        var store = services.GetRequiredService<IFileStore>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Патч");
        var archive = VersionCatalogTests.Archive(fixture.Root, "Lights", "1.0");
        var source = await library.AddLocalFile(fs.FromUnsanitizedFullPath(archive));
        const string relative = "archive/pc/mod/lights.archive";
        var original = Encoding.UTF8.GetBytes("Lights-1.0");
        var patched = Encoding.UTF8.GetBytes("Lights-1.0 + collection patch");
        using var input = new MemoryStream(original);
        var hash = await MultiHasher.HashStream(input);
        using var patch = new MemoryStream();
        BsDiff.BinaryPatch.Create(original, patched, patch);
        var manifest = new
        {
            info = new { name = "Patch", domainName = "cyberpunk2077" },
            mods = new[]
            {
                new
                {
                    name = "Lamp", version = "1.0", domainName = "cyberpunk2077",
                    source = new { type = "browse", md5 = source.AsLibraryFile().Md5.Value, url = "https://www.nexusmods.com/cyberpunk2077" },
                    patches = new Dictionary<string, Crc32Value> { [relative] = hash.Crc32 },
                },
            },
        };
        var path = Path.Combine(fixture.Root.FullName, "patched.zip");
        using (var descriptor = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var content = descriptor.CreateEntry("collection.json").Open())
                JsonSerializer.Serialize(content, manifest);
            using var delta = descriptor.CreateEntry($"patches/Lamp/{relative}.diff").Open();
            delta.Write(patch.ToArray());
        }

        var local = await library.AddLocalFile(fs.FromUnsanitizedFullPath(path));
        var slug = CollectionSlug.From("mylabx");
        var number = RevisionNumber.From(1);
        using var tx = db.BeginTransaction();
        tx.Add(local.Id, NexusModsCollectionLibraryFile.CollectionSlug, slug);
        tx.Add(local.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, number);
        var result = await tx.Commit();
        var file = NexusModsCollectionLibraryFile.Load(result.Db, local.Id);
        var revision = await services.GetRequiredService<NexusModsLibrary>().GetOrAddCollectionRevision(file, slug, number, default);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var download = Assert.Single(required);

        async Task<(EntityId Parent, EntityId Member, EntityId Child)> InstallAsync()
        {
            var collection = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, required);
            var snapshot = db.Db;
            Assert.True(CollectionDownloader.IsFullyInstalled(required, collection.AsCollectionGroup(), snapshot));
            var linked = Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(snapshot, source.Id));
            var member = NexusCollectionItemLoadoutGroup.Load(snapshot, linked.Id);
            Assert.Equal(download.Id, member.Download.Id);
            Assert.False(member.Contains(NexusCollectionItemLoadoutGroup.PendingDownload));
            Assert.False(linked.AsLoadoutItem().IsDisabled);
            var child = Assert.Single(linked.AsLoadoutItemGroup().Children);
            var content = LoadoutFile.Load(snapshot, child.Id);
            Assert.Equal((ulong)patched.Length, content.Size.Value);
            Assert.Equal(patched, await store.Load(content.Hash, token: default));
            Assert.Equal(original, await store.Load(hash.XxHash3, token: default));
            return (collection.Id, member.Id, content.Id);
        }

        var first = await InstallAsync();
        using (var interrupted = db.BeginTransaction())
        {
            interrupted.Retract(first.Member, NexusCollectionItemLoadoutGroup.Download, download.Id);
            interrupted.Retract(first.Member, NexusCollectionItemLoadoutGroup.IsRequired, true);
            interrupted.Add(first.Member, NexusCollectionItemLoadoutGroup.PendingDownload, download);
            interrupted.Add(first.Member, LoadoutItem.Disabled, Null.Instance);
            interrupted.Add(first.Child, LoadoutFile.Hash, hash.XxHash3);
            interrupted.Add(first.Child, LoadoutFile.Size, hash.Size);
            await interrupted.Commit();
        }
        var group = NexusCollectionLoadoutGroup.Load(db.Db, first.Parent);
        Assert.False(CollectionDownloader.IsFullyInstalled(required, group.AsCollectionGroup(), db.Db));
        Assert.Equal(first, await InstallAsync());
        Assert.Equal(first, await InstallAsync());
    }
}
