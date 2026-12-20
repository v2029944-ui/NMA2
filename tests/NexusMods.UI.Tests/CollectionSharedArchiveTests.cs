using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI.Pages.CollectionDownload;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Networking.NexusWebApi.Errors;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionSharedArchiveTests
{
    private const string First = "mylabx";
    private const string Second = "rainxy";

    private static async Task<LocalFile.ReadOnly> Archive(IServiceProvider services, NmaFixture fixture)
    {
        var archive = VersionCatalogTests.Archive(fixture.Root, "Moon", "1.0");
        return await services.GetRequiredService<ILibraryService>()
            .AddLocalFile(services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(archive));
    }

    private static async Task<NexusModsCollectionLibraryFile.ReadOnly> Descriptor(IServiceProvider services,
        NmaFixture fixture, LocalFile.ReadOnly archive, string slug, ulong number, string title)
    {
        var path = Path.Combine(fixture.Root.FullName, $"{slug}-{number}.zip");
        var source = new
        {
            type = "browse",
            md5 = archive.AsLibraryFile().Md5.Value,
            fileSize = archive.AsLibraryFile().Size.Value,
            url = "https://www.nexusmods.com/cyberpunk2077",
        };
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var json = zip.CreateEntry("collection.json").Open())
            JsonSerializer.Serialize(json, new
            {
                info = new { name = slug, domainName = "cyberpunk2077" },
                mods = new[] { new { name = title, version = "1.0", domainName = "cyberpunk2077", source } },
            });
        var descriptor = await services.GetRequiredService<ILibraryService>()
            .AddLocalFile(services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path));
        using var tx = services.GetRequiredService<IConnection>().BeginTransaction();
        tx.Add(descriptor.Id, NexusModsCollectionLibraryFile.CollectionSlug, CollectionSlug.From(slug));
        tx.Add(descriptor.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, RevisionNumber.From(number));
        var inserted = await tx.Commit();
        return NexusModsCollectionLibraryFile.Load(inserted.Db, descriptor.Id);
    }

    private static GraphQlResult<ICollectionRevision, NotFound> AdditionalMetadata(bool next)
    {
        var revision = Substitute.For<ICollectionRevision>();
        revision.Id.Returns(next ? 402 : 501);
        revision.RevisionNumber.Returns(next ? 2 : 1);
        revision.Status.Returns("published");
        revision.RevisionStatus.Returns("published");
        revision.ModFiles.Returns([]);
        revision.Collection.Id.Returns(next ? 19 : 20);
        revision.Collection.Slug.Returns(next ? First : Second);
        revision.Collection.Name.Returns(next ? "Двадцать модов" : "Погода");
        revision.Collection.Summary.Returns("Offline fixture");
        revision.Collection.Game.Id.Returns(3333);
        revision.Collection.User.MemberId.Returns(1);
        revision.Collection.User.Name.Returns("Lab");
        revision.Collection.User.Avatar.Returns("https://www.nexusmods.com/favicon.ico");
        revision.Collection.Category.Returns(_ => null!);
        return new GraphQlResult<ICollectionRevision, NotFound>(revision);
    }

    private static Task<CollectionRevisionMetadata.ReadOnly> IndexAsync(IServiceProvider services,
        NexusModsCollectionLibraryFile.ReadOnly file) => services.GetRequiredService<NexusModsLibrary>()
        .GetOrAddCollectionRevision(file, file.CollectionSlug, file.CollectionRevisionNumber, default);

    [Fact]
    public async Task TwoCollectionsAndAStandaloneModRetainDistinctMembershipsOnOneArchive()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var graph = services.GetRequiredService<IGraphQlClient>();
        var secondMetadata = AdditionalMetadata(next: false);
        graph.QueryCollectionRevision(CollectionSlug.From(Second), RevisionNumber.From(1), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(secondMetadata));
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Общие архивы");
        var db = services.GetRequiredService<IConnection>();
        var archive = await Archive(services, fixture);
        var originalPath = Path.Combine(fixture.Root.FullName, "Moon v1.0.zip");
        var original = await File.ReadAllBytesAsync(originalPath);
        var standalone = (await manager.InstallItem(LibraryItem.Load(db.Db, archive.Id), profile.LoadoutId)).LoadoutItemGroup!.Value;
        var first = await Descriptor(services, fixture, archive, First, 1, "Луна");
        var second = await Descriptor(services, fixture, archive, Second, 1, "Ночное небо");
        var firstRevision = await IndexAsync(services, first);
        var secondRevision = await IndexAsync(services, second);
        var a = CollectionDownloader.GetItems(firstRevision, CollectionDownloader.ItemType.Required);
        var b = CollectionDownloader.GetItems(secondRevision, CollectionDownloader.ItemType.Required);
        var firstGroup = await InstallCollectionJob.Create(services, profile.LoadoutId, first, firstRevision, a);
        var secondGroup = await InstallCollectionJob.Create(services, profile.LoadoutId, second, secondRevision, b);
        Assert.NotEqual(firstGroup.Id, secondGroup.Id);
        Assert.Equal(3, LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, archive.Id).Count());
        Assert.True(CollectionDownloader.IsFullyInstalled(a, firstGroup.AsCollectionGroup(), db.Db));
        Assert.True(CollectionDownloader.IsFullyInstalled(b, secondGroup.AsCollectionGroup(), db.Db));
        Assert.False(CollectionDownloader.IsFullyInstalled(a, secondGroup.AsCollectionGroup(), db.Db));
        Assert.False(CollectionDownloader.IsFullyInstalled(b, firstGroup.AsCollectionGroup(), db.Db));

        await services.GetRequiredService<CollectionDownloader>().DeleteCollectionLoadoutGroup(firstRevision, default);
        Assert.True(CollectionDownloader.IsFullyInstalled(b, secondGroup.AsCollectionGroup(), db.Db));
        var independent = LibraryLinkedLoadoutItem.Load(db.Db, standalone.Id);
        Assert.True(independent.IsValid());
        Assert.Equal(archive.Id, independent.LibraryItem.Id);
        Assert.Equal(2, LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, archive.Id).Count());
        Assert.Equal(secondGroup.Id, Assert.Single(NexusCollectionLoadoutGroup.All(db.Db)).Id);
        var untouched = archive.Rebase(db.Db);
        Assert.True(untouched.IsValid());
        Assert.Equal(archive.AsLibraryFile().Hash, untouched.AsLibraryFile().Hash);
        var child = Assert.Single(independent.AsLoadoutItemGroup().Children);
        var hash = LoadoutFile.Load(db.Db, child.Id).Hash;
        var stored = await services.GetRequiredService<IFileStore>().Load(hash, token: default);
        Assert.Equal("Moon-1.0"u8.ToArray(), stored);
        Assert.Equal(original, await File.ReadAllBytesAsync(originalPath));
    }

    [Fact]
    public async Task NetworkLossLeavesTheLocalRevisionIntactAndRetryAllowsAnOfflineComparison()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var archive = await Archive(services, fixture);
        var first = await Descriptor(services, fixture, archive, First, 1, "Луна");
        var original = await IndexAsync(services, first);
        var second = await Descriptor(services, fixture, archive, First, 2, "Полнолуние");
        var graph = services.GetRequiredService<IGraphQlClient>();
        var metadata = AdditionalMetadata(next: true);
        var online = false;
        var queries = 0;
        graph.QueryCollectionRevision(second.CollectionSlug, second.CollectionRevisionNumber, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                ++queries;
                return online ? ValueTask.FromResult(metadata)
                    : ValueTask.FromException<GraphQlResult<ICollectionRevision, NotFound>>(new HttpRequestException("offline"));
            });
        var db = services.GetRequiredService<IConnection>();
        await Assert.ThrowsAsync<HttpRequestException>(() => IndexAsync(services, second));
        Assert.Equal(original.Id, Assert.Single(CollectionRevisionMetadata.All(db.Db)).Id);
        Assert.Equal(1, queries);
        var api = services.GetRequiredService<NexusModsLibrary>();
        var review = new CollectionRevisionReview(db, api, original, first);
        Assert.Empty(review.Prepare(null, CancellationToken.None).Choices);
        online = true;
        var incoming = await IndexAsync(services, second);
        Assert.Equal(2, queries);
        online = false;
        var plan = review.Prepare(incoming, CancellationToken.None);
        Assert.Equal(original.Id, Assert.Single(plan.Choices).Revision.Id);
        Assert.Equal(incoming.Id, plan.Target.Revision.Id);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => review.ReadAsync(plan, 0, new CancellationToken(true)));
        var changes = string.Join('\n', await review.ReadAsync(plan, 0, CancellationToken.None));
        Assert.Contains(UiText.ReviewUiRenamed, changes);
        Assert.Contains("Луна", changes);
        Assert.Contains("Полнолуние", changes);
        Assert.Equal(2, queries);
        Assert.Empty(NexusCollectionLoadoutGroup.All(db.Db));
        Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, archive.Id));
    }
}
