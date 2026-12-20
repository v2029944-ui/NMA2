using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusModsLibrary = NexusMods.Networking.NexusWebApi.NexusModsLibrary;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionPatchPublicationTests
{
    private const string Relative = "archive/pc/mod/lights.archive";
    private static readonly byte[] Original = Encoding.UTF8.GetBytes("Lights-1.0");
    private static readonly byte[] Patched = Encoding.UTF8.GetBytes("Lights-1.0 with custom fixes");

    [Theory]
    [InlineData("unchanged")]
    [InlineData("hash")]
    [InlineData("size")]
    [InlineData("descriptor")]
    [InlineData("manifest")]
    [InlineData("uri")]
    [InlineData("subtype")]
    [InlineData("instructions")]
    public async Task TheFinalCommitOnlyEnablesPatchesForTheOriginalArchiveAndSelection(string change)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var library = services.GetRequiredService<ILibraryService>();
        var api = services.GetRequiredService<NexusModsLibrary>();
        var fs = services.GetRequiredService<IFileSystem>();
        var archive = await library.AddLocalFile(fs.FromUnsanitizedFullPath(VersionCatalogTests.Archive(fixture.Root, "Lights", "1.0")));
        var path = Path.Combine(fixture.Root.FullName, "lamp.zip");
        await WriteDescriptor(path, archive.AsLibraryFile());
        var local = await library.AddLocalFile(fs.FromUnsanitizedFullPath(path));
        var slug = CollectionSlug.From("mylabx");
        var number = RevisionNumber.From(1);
        using (var tx = connection.BeginTransaction())
        {
            tx.Add(local.Id, NexusModsCollectionLibraryFile.CollectionSlug, slug);
            tx.Add(local.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, number);
            await tx.Commit();
        }

        var file = NexusModsCollectionLibraryFile.Load(connection.Db, local.Id);
        var revision = await api.GetOrAddCollectionRevision(file, slug, number, default);
        var item = Assert.Single(CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required));
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Публикация");
        var parent = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, []);
        var approved = await InstallCollectionDownloadJob.Create(services, profile.LoadoutId, item, default);

        // Commit a real competing transaction between the real installer's commit and publication.
        // This produces the same order on every run without sleeps or polling.
        var interceptor = Substitute.For<ILoadoutManager>();
        interceptor.StageInstallAsync(Arg.Any<ITransaction>(), Arg.Any<LibraryItem.ReadOnly>(), Arg.Any<LoadoutId>(),
                Arg.Any<LoadoutItemGroupId>(), Arg.Any<string>(), Arg.Any<ILibraryItemInstaller?>(), Arg.Any<CancellationToken>())
            .Returns(call => manager.StageInstallAsync(call.ArgAt<ITransaction>(0), call.ArgAt<LibraryItem.ReadOnly>(1),
                call.ArgAt<LoadoutId>(2), call.ArgAt<LoadoutItemGroupId>(3), call.ArgAt<string>(4),
                call.ArgAt<ILibraryItemInstaller?>(5), call.ArgAt<CancellationToken>(6)));
        interceptor.InstallItemWrapper(profile.LoadoutId, Arg.Any<Func<ITransaction, Task<LoadoutItemGroupId>>>())
            .Returns(call => StageAndChangeSource(call.ArgAt<Func<ITransaction, Task<LoadoutItemGroupId>>>(1)));

        async Task<LoadoutItemGroup.ReadOnly> StageAndChangeSource(Func<ITransaction, Task<LoadoutItemGroupId>> stage)
        {
            var result = await manager.InstallItemWrapper(profile.LoadoutId, stage);
            Assert.Equal(result.Id, Assert.Single(NexusCollectionItemLoadoutGroup.PendingDownload.Find(connection.Db, item)));
            if (change == "unchanged") return result;

            using var tx = connection.BeginTransaction();
            switch (change)
            {
                case "hash": tx.Add(archive.Id, LibraryFile.Hash, file.AsLibraryFile().Hash); break;
                case "size": tx.Add(archive.Id, LibraryFile.Size, NexusMods.Paths.Size.FromLong(1)); break;
                case "descriptor": tx.Add(file.Id, LibraryFile.Size, NexusMods.Paths.Size.FromLong(1)); break;
                case "manifest": tx.Add(api.GetCollectionJsonFile(file).Id, LibraryFile.Hash, archive.AsLibraryFile().Hash); break;
                case "uri": tx.Add(item.Id, CollectionDownloadExternal.Uri, new Uri("https://example.invalid/replaced")); break;
                case "subtype": tx.Add(item.Id, CollectionDownloadBundled.BundledPath, RelativePath.FromUnsanitizedInput("other")); break;
                case "instructions": tx.Add(item.Id, CollectionDownload.Instructions, "New manual choices"); break;
                default: throw new ArgumentOutOfRangeException(nameof(change));
            }
            await tx.Commit();
            return result;
        }

        var job = new InstallCollectionDownloadJob
        {
            Logger = approved.Logger,
            Item = approved.Item,
            Group = approved.Group,
            TargetLoadout = approved.TargetLoadout,
            CollectionMod = approved.CollectionMod,
            SourceCollection = approved.SourceCollection,
            ServiceProvider = services,
            Connection = connection,
            FileStore = approved.FileStore,
            LibraryService = library,
            LoadoutManager = interceptor,
        };
        var context = Substitute.For<IJobContext<InstallCollectionDownloadJob>>();
        var failure = await Record.ExceptionAsync(async () =>
        {
            await job.StartAsync(context);
        });

        var db = connection.Db;
        var children = LoadoutItemGroup.Load(db, parent.Id).Children;
        var member = Assert.Single(children);
        var target = Assert.Single(LoadoutItemGroup.Load(db, member.Id).Children);
        var bytes = await approved.FileStore.Load(LoadoutFile.Load(db, target.Id).Hash, token: default);
        if (change == "unchanged")
        {
            Assert.Null(failure);
            Assert.Equal(member.Id, Assert.Single(NexusCollectionItemLoadoutGroup.All(db)).Id);
            Assert.False(LoadoutItem.Load(db, member.Id).IsDisabled);
            Assert.Empty(NexusCollectionItemLoadoutGroup.PendingDownload.Find(db, item));
            Assert.Equal(Patched, bytes);
            return;
        }

        Assert.NotNull(failure);
        Assert.IsType<InvalidDataException>(failure.GetBaseException());
        Assert.Empty(NexusCollectionItemLoadoutGroup.All(db));
        Assert.True(LoadoutItem.Load(db, member.Id).IsDisabled);
        Assert.Equal(member.Id, Assert.Single(NexusCollectionItemLoadoutGroup.PendingDownload.Find(db, item)));
        Assert.Equal(Original, bytes);
    }

    private static async Task WriteDescriptor(string path, LibraryFile.ReadOnly archive)
    {
        using var content = new MemoryStream(Original);
        var hash = await MultiHasher.HashStream(content);
        using var diff = new MemoryStream();
        BsDiff.BinaryPatch.Create(Original, Patched, diff);
        var mod = new
        {
            name = "Lamp",
            domainName = "cyberpunk2077",
            version = "1.0",
            source = new { type = "browse", md5 = archive.Md5.Value, url = "https://example.invalid/lamp" },
            patches = new Dictionary<string, Crc32Value> { [Relative] = hash.Crc32 },
        };
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var manifest = zip.CreateEntry("collection.json").Open())
            JsonSerializer.Serialize(manifest, new { info = new { name = "Lamp", domainName = "cyberpunk2077" }, mods = new[] { mod } });
        using var patch = zip.CreateEntry($"patches/Lamp/{Relative}.diff").Open();
        patch.Write(diff.ToArray());
    }
}
