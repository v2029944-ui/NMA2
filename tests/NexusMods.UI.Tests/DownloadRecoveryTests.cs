using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class DownloadRecoveryTests
{
    [Fact]
    public async Task AFailedSecondDownloadLeavesBothProfilesIntactAndResumesOnceAfterRestart()
    {
        using var fixture = new NmaFixture();
        LoadoutId first, second;
        ModRelease[] initial;
        Guid queueId;
        Dictionary<EntityId, string> files = [];
        EntityId missing;
        await using (var services = fixture.Open())
        {
            using var catalog = new VersionCatalog(services);
            var db = services.GetRequiredService<IConnection>();
            var manager = services.GetRequiredService<ILoadoutManager>();
            var game = NmaFixture.Game(services);
            first = (await manager.CreateLoadout(game, "Primary")).LoadoutId;
            second = (await manager.CreateLoadout(game, "Alternate")).LoadoutId;

            initial = [await Seed("Amber", 96121), await Seed("Slate", 96122)];
            foreach (var file in initial)
                foreach (var profile in new[] { first, second })
                    await manager.InstallItem(LibraryItem.Load(db.Db, file.Id), profile);

            var rows = await catalog.ReadAsync(first, default);
            var plan = initial.Select(file => Assert.Single(rows, r => r.File.Id == file.Id)).ToArray();
            missing = plan[1].Download!.Value.Id;
            var options = new BatchOptions(first, false, true, catalog.Relations());
            await Assert.ThrowsAsync<HttpRequestException>(() => catalog.UpdateBatchAsync(plan, true, false, default,
                async (remote, index, count, token) =>
                {
                    Assert.Equal(2, count);
                    if (index == 2)
                    {
                        Assert.Equal(missing, remote.Id);
                        throw new HttpRequestException("Test transfer interrupted");
                    }

                    return Assert.Single(await catalog.AddArchivesAsync([files[remote.Id]], token, expected: remote));
                }, options: options));
            var pending = Assert.Single(catalog.Pending());
            queueId = pending.Id;
            Assert.Equal(1, catalog.ReadyCount(pending));
            Assert.Empty(catalog.History());
            foreach (var source in initial)
            {
                Assert.True(LibraryFile.Load(db.Db, source.Id).IsValid());
                Assert.Equal(2, LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, source.Id).Count);
            }

            async Task<ModRelease> Seed(string name, uint number)
            {
                var nexusGame = NexusModsGameId.From(3333);
                using var tx = db.BeginTransaction();
                var mod = new NexusModsModPageMetadata.New(tx)
                {
                    Name = name,
                    Uid = new ModUid(ModId.From(number), nexusGame),
                    GameDomain = GameDomain.From("cyberpunk2077"),
                    UpdatedAt = DateTimeOffset.UtcNow,
                    DataUpdatedAt = DateTimeOffset.UtcNow,
                };

                (NexusModsFileMetadata.New Metadata, string Path) Create(string version, uint index, long timestamp)
                {
                    var archive = VersionCatalogTests.Archive(fixture.Root, name, version, name);
                    var path = Path.Combine(fixture.Root.FullName, $"{name}-{number}-{version.Replace('.', '-')}-{timestamp}.zip");
                    File.Move(archive, path);
                    return (new NexusModsFileMetadata.New(tx)
                    {
                        Uid = new FileUid(FileId.From(number * 10 + index), nexusGame),
                        ModPageId = mod.Id,
                        Name = name,
                        Version = version,
                        UploadedAt = DateTimeOffset.FromUnixTimeSeconds(timestamp),
                        Size = NexusMods.Paths.Size.FromLong(new FileInfo(path).Length),
                    }, path);
                }

                var old = Create("1.0", 0, 1751245300);
                var target = Create("1.1", 1, 1751320000);
                var saved = await tx.Commit();
                files.Add(saved.Remap(target.Metadata).Id, target.Path);
                return Assert.Single(await catalog.AddArchivesAsync([old.Path], default, expected: saved.Remap(old.Metadata)));
            }
        }

        await using var restarted = fixture.Open();
        using var recovered = new VersionCatalog(restarted);
        var connection = restarted.GetRequiredService<IConnection>();
        var ticket = Assert.Single(recovered.Pending());
        Assert.Equal(queueId, ticket.Id);
        Assert.Equal(1, recovered.ReadyCount(ticket));
        var retry = await recovered.ResumePlanAsync(ticket, default);
        var downloads = 0;
        var result = await recovered.UpdateBatchAsync(retry, true, false, default,
            async (remote, index, count, token) =>
            {
                downloads++;
                Assert.Equal(1, count);
                Assert.Equal(1, index);
                Assert.Equal(missing, remote.Id);
                return Assert.Single(await recovered.AddArchivesAsync([files[remote.Id]], token, expected: remote));
            }, options: new BatchOptions(first, false, true, recovered.Relations(), Resume: queueId));
        Assert.Equal(1, downloads);
        Assert.Equal(2, result.Profiles);
        Assert.Equal(2, result.Targets);
        Assert.Equal(4, result.Installations);
        Assert.Equal(2, result.Removed);
        Assert.Empty(recovered.Pending());
        Assert.Single(recovered.History());
        foreach (var id in files.Keys)
        {
            var item = Assert.Single(NexusModsLibraryItem.FindByFileMetadata(connection.Db, id));
            var links = LibraryLinkedLoadoutItem.FindByLibraryItem(connection.Db, item.Id)
                .Select(link => link.AsLoadoutItem().LoadoutId).ToArray();
            Assert.Equal(2, links.Length);
            Assert.Contains(first, links);
            Assert.Contains(second, links);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => recovered.ResumePlanAsync(ticket, default));
    }
}
