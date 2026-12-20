using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusModsLibrary = NexusMods.Networking.NexusWebApi.NexusModsLibrary;
using NexusMods.Paths;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionSourceGuardTests
{
    [Fact]
    public async Task BlankInstructionsRemainEquivalentToAnAbsentInstructionAcrossSnapshots()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var (file, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Пробелы");
        var db = services.GetRequiredService<IConnection>();
        var row = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required)[0];
        using var tx = db.BeginTransaction();
        tx.Add(row.Id, CollectionDownload.Instructions, "  \t\r\n ");
        await tx.Commit();

        var parent = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, [row]);
        Assert.Equal(parent.Id, Assert.Single(NexusCollectionLoadoutGroup.All(db.Db)).Id);
        Assert.Equal(row.Id, Assert.Single(NexusCollectionItemLoadoutGroup.All(db.Db)).Download.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ASecondSourceOnABundleBlocksBothTheRowAndTheBatch(bool fullExternal)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var (file, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Источники");
        var db = services.GetRequiredService<IConnection>();
        var items = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var parent = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, [items[0]]);
        var target = items[1];
        using var tx = db.BeginTransaction();
        tx.Add(target.Id, CollectionDownloadExternal.ManualOnly, Null.Instance);
        if (fullExternal)
        {
            tx.Add(target.Id, CollectionDownloadExternal.Md5, file.AsLibraryFile().Md5.Value);
            tx.Add(target.Id, CollectionDownloadExternal.Size, file.AsLibraryFile().Size);
            tx.Add(target.Id, CollectionDownloadExternal.Uri, new Uri("https://example.invalid/archive"));
        }

        var snapshot = (await tx.Commit()).Db;
        var row = target.Rebase(snapshot);
        Assert.True(row.TryGetAsCollectionDownloadBundled(out _));
        if (fullExternal) Assert.True(row.TryGetAsCollectionDownloadExternal(out _));
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await InstallCollectionDownloadJob.Create(services, profile.LoadoutId, row, default);
        });
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await InstallCollectionJob.Create(services, profile.LoadoutId, file.Rebase(snapshot), revision.Rebase(snapshot), [row]);
        });
        Assert.Equal(parent.Id, Assert.Single(NexusCollectionLoadoutGroup.All(db.Db)).Id);
        Assert.Equal(items[0].Id, Assert.Single(NexusCollectionItemLoadoutGroup.All(db.Db)).Download.Id);
    }

    [Theory]
    [InlineData("cyberpunk2077", 3333, 3333, 3333, true)]
    [InlineData("skyrimspecialedition", 1704, 1704, 1704, true)]
    [InlineData("cyberpunk2077", 1704, 1704, 1704, false)]
    [InlineData("cyberpunk2077", 1704, 3333, 3333, false)]
    [InlineData("cyberpunk2077", 3333, 1704, 1704, false)]
    [InlineData("cyberpunk2077", 3333, 3333, 1704, false)]
    public async Task AModUsesItsOwnDeclaredGameForBothIdsAndItsLinkedFile(
        string domain, int modGame, int fileGame, int metadataGame, bool accepted)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var (file, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Игра файла");
        var db = services.GetRequiredService<IConnection>();
        var items = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var parent = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, [items[0]]);
        var target = items[1];
        Assert.True(target.TryGetAsCollectionDownloadBundled(out var bundle));

        // Convert one uninstalled fixture entry to a Nexus file without requesting a download.
        var path = Path.Combine(fixture.Root.FullName, "collection.json");
        using (var archive = ZipFile.OpenRead(Path.Combine(fixture.Root.FullName, "bundle.zip")))
        using (var stream = archive.GetEntry("collection.json")!.Open())
        {
            var manifest = JsonNode.Parse(stream)!;
            var mod = manifest["mods"]![target.ArrayIndex]!;
            mod["domainName"] = domain;
            mod["source"] = new JsonObject { ["type"] = "nexus", ["modId"] = 101, ["fileId"] = 202 };
            await File.WriteAllTextAsync(path, manifest.ToJsonString());
        }

        var source = await services.GetRequiredService<ILibraryService>()
            .AddLocalFile(services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path));
        var json = services.GetRequiredService<NexusModsLibrary>().GetCollectionJsonFile(file);
        using var tx = db.BeginTransaction();
        var modUid = new ModUid(ModId.From(101), NexusModsGameId.From((uint)modGame));
        var page = new NexusModsModPageMetadata.New(tx)
        {
            Name = target.Name,
            Uid = modUid,
            GameDomain = GameDomain.From(domain),
            UpdatedAt = DateTimeOffset.UtcNow,
            DataUpdatedAt = DateTimeOffset.UtcNow,
        };
        var metadata = new NexusModsFileMetadata.New(tx)
        {
            Uid = new FileUid(FileId.From(202), NexusModsGameId.From((uint)metadataGame)),
            ModPageId = page.Id,
            Name = target.Name,
            Version = "1.0",
            UploadedAt = DateTimeOffset.FromUnixTimeSeconds(1751245300),
            Size = NexusMods.Paths.Size.FromLong(100),
        };
        tx.Add(json.Id, LibraryFile.Hash, source.AsLibraryFile().Hash);
        tx.Add(json.Id, LibraryFile.Size, source.AsLibraryFile().Size);
        tx.Retract(target.Id, CollectionDownloadBundled.BundledPath, bundle.BundledPath);
        tx.Add(target.Id, CollectionDownloadNexusMods.FileUid, new FileUid(FileId.From(202), NexusModsGameId.From((uint)fileGame)));
        tx.Add(target.Id, CollectionDownloadNexusMods.ModUid, modUid);
        tx.Add(target.Id, CollectionDownloadNexusMods.FileMetadata, metadata.Id);
        var snapshot = (await tx.Commit()).Db;
        var row = target.Rebase(snapshot);
        Assert.False(row.TryGetAsCollectionDownloadBundled(out _));
        Assert.True(row.TryGetAsCollectionDownloadNexusMods(out _));

        if (accepted)
        {
            var job = await InstallCollectionDownloadJob.Create(services, profile.LoadoutId, row, default);
            Assert.Equal(row.Id, job.Item.Id);
            Assert.Equal(domain, job.CollectionMod.DomainName.Value);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
            {
                await InstallCollectionDownloadJob.Create(services, profile.LoadoutId, row, default);
            });
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
            {
                await InstallCollectionJob.Create(services, profile.LoadoutId, file.Rebase(snapshot), revision.Rebase(snapshot), [row]);
            });
        }

        Assert.Equal(parent.Id, Assert.Single(NexusCollectionLoadoutGroup.All(db.Db)).Id);
        Assert.Equal(items[0].Id, Assert.Single(NexusCollectionItemLoadoutGroup.All(db.Db)).Download.Id);
    }
}
