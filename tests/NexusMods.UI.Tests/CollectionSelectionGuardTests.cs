using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionSelectionGuardTests
{
    [Theory]
    [InlineData("optional")]
    [InlineData("index")]
    [InlineData("bundle")]
    [InlineData("instructions")]
    [InlineData("manifest")]
    public async Task PendingConfirmationIsInvalidatedByAnyChangeIncludingAnUnselectedRow(string change)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var (file, revision) = await CollectionRepeatTests.Import(services, fixture, omitLast: false);
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Ревизия");
        var db = services.GetRequiredService<IConnection>();
        var items = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var selected = items[0];
        var other = items[1];
        using var tx = db.BeginTransaction();
        switch (change)
        {
            case "optional":
                tx.Add(other.Id, CollectionDownload.IsOptional, true);
                break;
            case "index":
                tx.Add(selected.Id, CollectionDownload.ArrayIndex, other.ArrayIndex);
                break;
            case "bundle":
                tx.Add(selected.Id, CollectionDownloadBundled.BundledPath, RelativePath.FromUnsanitizedInput("different"));
                break;
            case "instructions":
                tx.Add(other.Id, CollectionDownload.Instructions, "New manual choices");
                break;
            case "manifest":
                var json = services.GetRequiredService<NexusModsLibrary>().GetCollectionJsonFile(file);
                tx.Add(json.Id, LibraryFile.Hash, file.AsLibraryFile().Hash);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }
        await tx.Commit();
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, [selected]);
        });
        Assert.Empty(NexusCollectionLoadoutGroup.All(db.Db));
        Assert.Empty(NexusCollectionItemLoadoutGroup.All(db.Db));
    }

    [Fact]
    public async Task AnExtraKeepsTheDisabledParentAndAManualPriorityOnItsExistingMember()
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Выбор");
        var path = Path.Combine(fixture.Root.FullName, "two.zip");
        var names = new[] { "essential", "extra" };
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var name in names)
            {
                using var output = zip.CreateEntry($"bundled/{name}/archive/pc/mod/{name}.archive").Open();
                output.WriteByte((byte)name.Length);
            }
            using var json = zip.CreateEntry("collection.json").Open();
            JsonSerializer.Serialize(json, new
            {
                info = new { name = "Profile", domainName = "cyberpunk2077" },
                mods = names.Select((name, index) => new
                {
                    name,
                    optional = index == 1,
                    version = "1.0",
                    domainName = "cyberpunk2077",
                    source = new { type = "bundle", fileExpression = name },
                }),
            });
        }
        var entry = await services.GetRequiredService<ILibraryService>()
            .AddLocalFile(services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path));
        var db = services.GetRequiredService<IConnection>();
        var slug = CollectionSlug.From("mylabx");
        var number = RevisionNumber.From(1);
        using var tx = db.BeginTransaction();
        tx.Add(entry.Id, NexusModsCollectionLibraryFile.CollectionSlug, slug);
        tx.Add(entry.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, number);
        var result = await tx.Commit();
        var file = NexusModsCollectionLibraryFile.Load(result.Db, entry.Id);
        var revision = await services.GetRequiredService<NexusModsLibrary>().GetOrAddCollectionRevision(file, slug, number, default);
        var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var optional = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Optional);
        var parent = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, required);
        var member = Assert.Single(NexusCollectionItemLoadoutGroup.All(db.Db));
        var priority = Assert.Single(LoadoutItemGroupPriority.FindByTarget(db.Db, member.Id));
        var manual = ConflictPriority.From(900);
        using (var edit = db.BeginTransaction())
        {
            edit.Add(parent.Id, LoadoutItem.Disabled, Null.Instance);
            edit.Add(priority.Id, LoadoutItemGroupPriority.Priority, manual);
            await edit.Commit();
        }

        var updated = await InstallCollectionJob.Create(services, profile.LoadoutId, file, revision, optional);
        Assert.Equal(parent.Id, updated.Id);
        Assert.True(LoadoutItem.Load(db.Db, parent.Id).IsDisabled);
        Assert.False(LoadoutItem.Load(db.Db, member.Id).IsDisabled);
        Assert.Equal(manual, Assert.Single(LoadoutItemGroupPriority.FindByTarget(db.Db, member.Id)).Priority);
        Assert.True(CollectionDownloader.IsFullyInstalled([.. required, .. optional], updated.AsCollectionGroup(), db.Db));
        Assert.Equal(2, NexusCollectionItemLoadoutGroup.All(db.Db).Count());
    }
}
