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
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk.Jobs;

namespace NexusMods.UI.Tests;

public sealed class OptionalInstallTests
{
    private static async Task<(InstallCollectionDownloadJob First, InstallCollectionDownloadJob Second)> PrepareAsync(
        IServiceProvider services, NmaFixture fixture)
    {
        var profile = await services.GetRequiredService<ILoadoutManager>()
            .CreateLoadout(NmaFixture.Game(services), "Выбор дополнений");
        var path = Path.Combine(fixture.Root.FullName, "choices.zip");
        var names = new[] { "core", "rain", "snow" };
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var name in names)
            {
                using var output = zip.CreateEntry($"bundled/{name}/archive/pc/mod/{name}.archive").Open();
                output.WriteByte((byte)name[0]);
            }
            using var json = zip.CreateEntry("collection.json").Open();
            JsonSerializer.Serialize(json, new
            {
                info = new { name = "Погода", domainName = "cyberpunk2077" },
                mods = names.Select(name => new
                {
                    name,
                    version = "1.0",
                    domainName = "cyberpunk2077",
                    optional = name != "core",
                    source = new { type = "bundle", fileExpression = name },
                }),
            });
        }

        var library = services.GetRequiredService<ILibraryService>();
        var entry = await library.AddLocalFile(services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path));
        var db = services.GetRequiredService<IConnection>();
        var slug = CollectionSlug.From("mylabx");
        var number = RevisionNumber.From(1);
        using var tx = db.BeginTransaction();
        tx.Add(entry.Id, NexusModsCollectionLibraryFile.CollectionSlug, slug);
        tx.Add(entry.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, number);
        var result = await tx.Commit();
        var file = NexusModsCollectionLibraryFile.Load(result.Db, entry.Id);
        var api = services.GetRequiredService<NexusModsLibrary>();
        var revision = await api.GetOrAddCollectionRevision(file, slug, number, default);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var optional = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Optional);
        Assert.Single(required);
        Assert.Equal(2, optional.Length);
        await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, required);
        Assert.Single(NexusCollectionItemLoadoutGroup.All(db.Db));

        // Both clicks were accepted before a status update reached the window.
        var first = await InstallCollectionDownloadJob.Create(services, profile.LoadoutId, optional[0], default);
        var second = await InstallCollectionDownloadJob.Create(services, profile.LoadoutId, optional[0], default);
        return (first, second);
    }

    [Fact]
    public async Task TwoClicksOnOneExtraReturnTheSameGroupWithoutInstallingTheOtherExtra()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var (first, second) = await PrepareAsync(services, fixture);
        var monitor = services.GetRequiredService<IJobMonitor>();
        var a = monitor.Begin<InstallCollectionDownloadJob, LoadoutItemGroup.ReadOnly>(first);
        var b = monitor.Begin<InstallCollectionDownloadJob, LoadoutItemGroup.ReadOnly>(second);
        var one = await a;
        var two = await b;
        Assert.Equal(one.Id, two.Id);
        var db = services.GetRequiredService<IConnection>().Db;
        var extra = Assert.Single(NexusCollectionItemLoadoutGroup.All(db), entry => !entry.IsRequired);
        Assert.Equal(one.Id, extra.Id);
        Assert.Equal(first.Item.Id, extra.Download.Id);
        Assert.Equal(first.Group.Id, LoadoutItem.Load(db, extra.Id).Parent.Id);
        Assert.Equal(2, NexusCollectionItemLoadoutGroup.All(db).Count());
    }

    [Fact]
    public async Task AQueuedExtraCannotInstallAfterTheCollectionArchiveChanged()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var (job, _) = await PrepareAsync(services, fixture);
        var db = services.GetRequiredService<IConnection>();
        using (var tx = db.BeginTransaction())
        {
            tx.Add(job.SourceCollection.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, RevisionNumber.From(2));
            await tx.Commit();
        }
        var monitor = services.GetRequiredService<IJobMonitor>();
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await monitor.Begin<InstallCollectionDownloadJob, LoadoutItemGroup.ReadOnly>(job);
        });
        Assert.True(Assert.Single(NexusCollectionItemLoadoutGroup.All(db.Db)).IsRequired);
    }
}
