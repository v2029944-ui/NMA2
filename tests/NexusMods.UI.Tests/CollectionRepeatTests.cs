using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Collections;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Networking.NexusWebApi.Errors;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.NexusModsApi;
using NexusMods.StandardGameLocators.TestHelpers;
using NSubstitute;

namespace NexusMods.UI.Tests;

public sealed class CollectionRepeatTests
{
    private const int Count = 20;
    private const string Slug = "mylabx";
    private static string Bundle(int i) => $"part-{i:D2}";

    private static void WriteCollection(string path)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var numbers = Enumerable.Range(1, Count).ToArray();
        foreach (var i in numbers)
        {
            using var stream = archive.CreateEntry($"bundled/{Bundle(i)}/archive/pc/mod/pack-{i:D2}.archive").Open();
            stream.WriteByte((byte)i);
        }

        var manifest = new
        {
            info = new { name = "Двадцать модов", domainName = "cyberpunk2077" },
            // Reverse the file order so the installed priority has to follow the rules.
            mods = numbers.Reverse().Select(i => new
            {
                name = Bundle(i), version = "1.0", domainName = "cyberpunk2077",
                source = new { type = "bundle", fileExpression = Bundle(i) },
            }),
            modRules = numbers.Take(Count - 1).Select(i => new
            {
                type = "before",
                source = new { fileExpression = Bundle(i) },
                reference = new { fileExpression = Bundle(i + 1) },
            }),
        };
        using var json = archive.CreateEntry("collection.json").Open();
        JsonSerializer.Serialize(json, manifest);
    }

    private static IGraphQlClient Metadata()
    {
        var revision = Substitute.For<ICollectionRevision>();
        revision.Id.Returns(401);
        revision.RevisionNumber.Returns(1);
        revision.Status.Returns("published");
        revision.RevisionStatus.Returns("published");
        revision.ModFiles.Returns([]);
        revision.Collection.Id.Returns(19);
        revision.Collection.Slug.Returns(Slug);
        revision.Collection.Name.Returns("Двадцать модов");
        revision.Collection.Summary.Returns("Local fixture");
        revision.Collection.Game.Id.Returns(3333);
        revision.Collection.User.MemberId.Returns(1);
        revision.Collection.User.Name.Returns("Lab");
        revision.Collection.User.Avatar.Returns("https://www.nexusmods.com/favicon.ico");
        revision.Collection.Category.Returns(_ => null!);
        var graph = Substitute.For<IGraphQlClient>();
        var result = new GraphQlResult<ICollectionRevision, NotFound>(revision);
        graph.QueryCollectionRevision(CollectionSlug.From(Slug), RevisionNumber.From(1), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(result));
        var revisions = new GraphQlResult<(RevisionNumber Number, RevisionStatus Status)[], NotFound>(
            [(RevisionNumber.From(1), RevisionStatus.Published)]);
        graph.QueryCollectionRevisionNumbers(CollectionSlug.From(Slug), GameDomain.From("cyberpunk2077"), Arg.Any<CancellationToken>())
            .Returns(ValueTask.FromResult(revisions));
        return graph;
    }

    [Fact]
    public async Task RequiredBundlesFollowRulesAndReinstallWithoutDuplicates()
    {
        using var fixture = new NmaFixture();
        var graph = Metadata();
        await using var services = Startup.AddTestServices(new ServiceCollection().AddLogging(),
                $"{fixture.Root.Name}/NMA2", inMemory: false, GameStore.Steam)
            .AddSingleton(graph).BuildServiceProvider();
        services.GetServices<IGameLocator>().OfType<UniversalStubbedGameLocator<Cyberpunk2077Game>>().Single()
            .LocatorIds = [LocatorId.From("1091500")];
        var db = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Коллекции");
        var path = Path.Combine(fixture.Root.FullName, "collection.zip");
        WriteCollection(path);
        var entry = await services.GetRequiredService<ILibraryService>()
            .AddLocalFile(services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path));
        var slug = CollectionSlug.From(Slug);
        var number = RevisionNumber.From(1);
        using (var tx = db.BeginTransaction())
        {
            tx.Add(entry.Id, NexusModsCollectionLibraryFile.CollectionSlug, slug);
            tx.Add(entry.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, number);
            await tx.Commit();
        }

        var api = services.GetRequiredService<NexusModsLibrary>();
        async Task<EntityId[]> Install()
        {
            var file = NexusModsCollectionLibraryFile.Load(db.Db, entry.Id);
            var revision = await api.GetOrAddCollectionRevision(file, slug, number, default);
            var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
            Assert.Equal(Count, required.Length);
            Assert.Equal(Count - 1, CollectionDownloadRules.All(db.Db).Count());
            Assert.True(CollectionDownloader.IsFullyDownloaded(required, db.Db));
            var group = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, required);
            var snapshot = db.Db;
            Assert.True(CollectionDownloader.IsFullyInstalled(required, group.AsCollectionGroup(), snapshot));
            Assert.Equal(group.Id, Assert.Single(NexusCollectionLoadoutGroup.All(snapshot)).Id);
            Assert.False(LoadoutItem.Load(snapshot, group.Id).IsDisabled);
            var children = NexusCollectionItemLoadoutGroup.All(snapshot).ToArray();
            Assert.Equal(Count, children.Length);
            var order = children.OrderBy(x => LoadoutItemGroupPriority.FindByTarget(snapshot, x.Id).Single().Priority).ToArray();
            Assert.Equal(Enumerable.Range(1, Count).Select(Bundle), order.Select(x => LoadoutItem.Load(snapshot, x.Id).Name));
            foreach (var child in children)
            {
                Assert.Equal(group.Id, LoadoutItem.Load(snapshot, child.Id).Parent.Id);
                var payload = Assert.Single(child.AsLoadoutItemGroup().Children);
                Assert.True(LoadoutFile.Load(snapshot, payload.Id).IsValid());
            }
            return order.Select(x => x.Id).Prepend(group.Id).ToArray();
        }

        var first = await Install();
        var again = await Install();
        Assert.Equal(first, again);
        await graph.Received(1).QueryCollectionRevision(slug, number, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnInterruptedCollectionResumesButACompleteOneRetainsUserChoices(bool interrupted)
    {
        using var fixture = new NmaFixture();
        await using var services = ServicesFor(fixture);
        var database = services.GetRequiredService<IConnection>();
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Выбор пользователя");
        var (file, revision) = await Import(services, fixture, omitLast: false);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);

        var initial = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision,
            interrupted ? required.Take(Count / 2).ToArray() : required);
        Assert.Equal(interrupted, LoadoutItem.Load(database.Db, initial.Id).IsDisabled);
        var previous = NexusCollectionItemLoadoutGroup.All(database.Db).Select(child => child.Id).ToArray();
        Assert.Equal(interrupted ? Count / 2 : Count, previous.Length);

        var priority = LoadoutItemGroupPriority.FindByTarget(database.Db, previous[0]).Single();
        var manual = ConflictPriority.From(900);
        if (!interrupted)
        {
            using var tx = database.BeginTransaction();
            tx.Add(initial.Id, LoadoutItem.Disabled, NexusMods.MnemonicDB.Abstractions.ElementComparers.Null.Instance);
            tx.Add(priority.Id, LoadoutItemGroupPriority.Priority, manual);
            await tx.Commit();
        }

        var repeated = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, required);
        var snapshot = database.Db;
        Assert.Equal(initial.Id, repeated.Id);
        Assert.Equal(Count, NexusCollectionItemLoadoutGroup.All(snapshot).Count());
        Assert.All(previous, id => Assert.True(NexusCollectionItemLoadoutGroup.Load(snapshot, id).IsValid()));
        Assert.True(CollectionDownloader.IsFullyInstalled(required, repeated.AsCollectionGroup(), snapshot));
        Assert.Equal(!interrupted, LoadoutItem.Load(snapshot, repeated.Id).IsDisabled);
        if (!interrupted)
            Assert.Equal(manual, LoadoutItemGroupPriority.FindByTarget(snapshot, previous[0]).Single().Priority);
    }

    [Fact]
    public async Task MissingBundleCannotProduceAnEnabledGroupOrAnEmptyInstalledMod()
    {
        using var fixture = new NmaFixture();
        await using var services = ServicesFor(fixture);
        var database = services.GetRequiredService<IConnection>();
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Неполный архив");
        var (file, revision) = await Import(services, fixture, omitLast: true);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        Assert.Equal(Count, required.Length);
        var group = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, required);
        Assert.False(CollectionDownloader.IsFullyInstalled(required, group.AsCollectionGroup(), database.Db));
        Assert.True(LoadoutItem.Load(database.Db, group.Id).IsDisabled);
        var installed = NexusCollectionItemLoadoutGroup.All(database.Db).ToArray();
        Assert.Equal(Count - 1, installed.Length);
        Assert.All(installed, item => Assert.Single(item.AsLoadoutItemGroup().Children));
        Assert.DoesNotContain(installed, item => item.Download.Name == Bundle(Count));
    }

    [Fact]
    public async Task AQueuedJobMustNotUseTheFileOfAReplacedRevision()
    {
        using var fixture = new NmaFixture();
        await using var services = ServicesFor(fixture);
        var database = services.GetRequiredService<IConnection>();
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Ревизия");
        var (file, revision) = await Import(services, fixture, omitLast: false);
        var items = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        using (var tx = database.BeginTransaction())
        {
            tx.Add(file.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, RevisionNumber.From(2));
            await tx.Commit();
        }
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, items);
        });
        Assert.Empty(NexusCollectionLoadoutGroup.All(database.Db));
        Assert.Empty(NexusCollectionItemLoadoutGroup.All(database.Db));
    }

    internal static ServiceProvider ServicesFor(NmaFixture fixture)
    {
        var services = Startup.AddTestServices(new ServiceCollection().AddLogging(),
                $"{fixture.Root.Name}/NMA2", inMemory: false, GameStore.Steam)
            .AddSingleton(Metadata())
            .AddSingleton(Substitute.For<NexusMods.UI.Sdk.IWindowNotificationService>())
            .AddSingleton(s => new HttpClient(s.GetRequiredService<NexusAccountTests.FixtureHandler>(), disposeHandler: false))
            .BuildServiceProvider();
        services.GetServices<IGameLocator>().OfType<UniversalStubbedGameLocator<Cyberpunk2077Game>>().Single()
            .LocatorIds = [LocatorId.From("1091500")];
        return services;
    }

    internal static async Task<(NexusModsCollectionLibraryFile.ReadOnly, CollectionRevisionMetadata.ReadOnly)> Import(
        IServiceProvider services, NmaFixture fixture, bool omitLast)
    {
        var path = Path.Combine(fixture.Root.FullName, "bundle.zip");
        WriteCollection(path);
        if (omitLast)
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
            var expected = $"bundled/{Bundle(Count)}/archive/pc/mod/pack-{Count:D2}.archive";
            Assert.Single(zip.Entries, entry => entry.FullName == expected).Delete();
        }
        var library = services.GetRequiredService<ILibraryService>();
        var source = await library.AddLocalFile(services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path));
        var db = services.GetRequiredService<IConnection>();
        var slug = CollectionSlug.From(Slug);
        var number = RevisionNumber.From(1);
        using var tx = db.BeginTransaction();
        tx.Add(source.Id, NexusModsCollectionLibraryFile.CollectionSlug, slug);
        tx.Add(source.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, number);
        var committed = await tx.Commit();
        var file = NexusModsCollectionLibraryFile.Load(committed.Db, source.Id);
        var revision = await services.GetRequiredService<NexusModsLibrary>().GetOrAddCollectionRevision(file, slug, number, default);
        return (file, revision);
    }
}
