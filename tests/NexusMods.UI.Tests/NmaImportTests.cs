using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Workbench;
using NexusMods.Archives.Nx.FileProviders;
using NexusMods.Archives.Nx.Headers;
using NexusMods.DataModel;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.NexusModsApi;
using NexusMods.Sdk.Resources;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

internal sealed class NmaFixture : IDisposable
{
    private readonly string _name = $"NMA2-Import-{Guid.NewGuid():N}";
    public DirectoryInfo Root { get; }
    public string Folder => Path.Combine(Root.FullName, "NexusMods.App", "DataModel");
    public string Archives => Path.Combine(Folder, "Archives");
    public string Target => Path.Combine(Root.FullName, "NMA2");
    public NmaSource Source => new(Path.GetDirectoryName(Folder)!, []);
    public NmaFixture() => Root = Directory.CreateDirectory(FileSystem.Shared.GetKnownPath(KnownPath.EntryDirectory).Combine(_name).ToString());

    public ServiceProvider Open(bool source = false)
    {
        var relative = source ? $"{_name}/NexusMods.App/DataModel" : $"{_name}/NMA2";
        var service = Startup.AddTestServices(new ServiceCollection().AddLogging(), relative, inMemory: false,
            GameStore.Steam).BuildServiceProvider();
        service.GetServices<IGameLocator>().OfType<UniversalStubbedGameLocator<Cyberpunk2077Game>>().Single()
            .LocatorIds = [LocatorId.From("1091500")];
        return service;
    }

    public static GameInstallation Game(IServiceProvider service) => service.GetRequiredService<IGameRegistry>()
        .LocateGameInstallations().Single(g => g.LocatorResult.Locator is UniversalStubbedGameLocator<Cyberpunk2077Game>);

    public async Task Populate()
    {
        await using var service = Open(source: true);
        var manager = service.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(Game(service), "Ночной город");
        var library = service.GetRequiredService<ILibraryService>();
        var conn = service.GetRequiredService<IConnection>();
        var fs = service.GetRequiredService<IFileSystem>();
        foreach (var (name, version, file, installed) in new[]
        {
            ("Неон", "1.11.3", "neon", true),
            ("Неон", "1.11.4", "neon", false),
            ("После дождя", "2.1.0", "rain", true),
            ("Северное сияние", "3.8.2", "sky", false),
        })
        {
            var cover = version == "1.11.3" ? VersionArt.FullCover(1) : null;
            var path = VersionCatalogTests.Archive(Root, name, version, file, cover);
            var entry = await library.AddLocalFile(fs.FromUnsanitizedFullPath(path));
            if (installed) await manager.InstallItem(LibraryItem.Load(conn.Db, entry.Id), profile.LoadoutId);
            File.Delete(path);
        }
        var group = LoadoutItem.FindByLoadout(conn.Db, profile.Id).First(i => i.Contains(LibraryLinkedLoadoutItem.LibraryItem));
        using var tx = conn.BeginTransaction();
        tx.Add(group.Id, LoadoutItem.Disabled, Null.Instance);
        var priority = LoadoutItemGroupPriority.FindByTarget(conn.Db, group.Id).Single();
        tx.Add(priority.Id, LoadoutItemGroupPriority.Priority, ConflictPriority.From(456));
        var order = tx.TempId();
        tx.Add(order, SortOrder.Loadout, profile.Id);
        tx.Add(order, SortOrder.SortOrderTypeId, Guid.NewGuid());
        tx.Add(order, SortOrder.LegacyParent, profile.LoadoutId);
        _ = new SortOrderItem.New(tx) { ParentSortOrderId = order, SortIndex = 5 };
        _ = new UpdateDocument.New(tx) { Key = "test/unrelated", Payload = "not a library record" };
        await tx.Commit();
        await manager.CopyLoadout(profile.LoadoutId, suggestedName: "Снимки города");
    }

    public static string[] Digest(string path) => Directory.GetFiles(path, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(f => $"{Path.GetRelativePath(path, f)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))}").ToArray();

    public void Dispose() => Root.Delete(recursive: true);
}

[Collection("NMA2 batch database")]
public sealed class NmaImportTests
{
    [Fact]
    public async Task CollectionManifestsAreExcludedBeforeCountingWithoutDroppingRealArchives()
    {
        using var lab = new NmaFixture();
        await lab.Populate();
        var legacy = $"{Guid.NewGuid():D}.tmp";
        var mod = $"{Guid.NewGuid():D}.tmp";
        var nested = $"{Guid.NewGuid():D}.tmp";
        await using (var source = lab.Open(source: true))
        {
            var conn = source.GetRequiredService<IConnection>();
            var library = source.GetRequiredService<ILibraryService>();
            var fs = source.GetRequiredService<IFileSystem>();
            using var tx = conn.BeginTransaction();
            async Task Add(string archive, bool marked, params string[] files)
            {
                var path = Path.Combine(lab.Root.FullName, archive);
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    foreach (var entry in files)
                    {
                        using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
                        writer.Write(JsonSerializer.Serialize(new { name = archive }));
                    }
                }
                var file = await library.AddLibraryFile(tx, fs.FromUnsanitizedFullPath(path));
                if (marked)
                {
                    tx.Add(file.Id, NexusModsCollectionLibraryFile.CollectionSlug, CollectionSlug.From("abcdef"));
                    tx.Add(file.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, RevisionNumber.From(1));
                }
                File.Delete(path);
            }
            await Add("bundle.zip", true, "collection.json", "bundled/readme.txt");
            await Add(legacy, false, "Collection.JSON");
            await Add(mod, false, "collection.json", "archive/pc/mod/real.archive");
            await Add(nested, false, "data/collection.json");
            await Add("personal.zip", false, "collection.json");
            await tx.Commit();
        }
        var before = NmaFixture.Digest(lab.Folder);
        await using var target = lab.Open();
        var api = target.GetRequiredService<INmaImportService>();
        var connTarget = target.GetRequiredService<IConnection>();
        var txBefore = connTarget.Db.BasisTxId;
        var preview = await api.PreviewAsync(lab.Source, null, default);
        preview.Mods.Should().HaveCount(7);
        preview.Mods.Select(m => m.FileName).Should().Contain([mod, nested, "personal.zip"])
            .And.NotContain(legacy).And.NotContain("bundle.zip");
        preview.Profiles.Should().OnlyContain(p => p.Mods.Length == 2);
        connTarget.Db.BasisTxId.Should().Be(txBefore);
        NmaFixture.Digest(lab.Folder).Should().Equal(before);
    }

    [Fact]
    public async Task OriginalNexusIdsVersionsAndCachedArtworkAreAvailableWithoutAnAccount()
    {
        using var lab = new NmaFixture();
        var image = VersionArt.FullCover(2);
        var game = NexusModsGameId.From(3333);
        var uid = new ModUid(ModId.From(50001), game);
        await using (var original = lab.Open(source: true))
        {
            var conn = original.GetRequiredService<IConnection>();
            var library = original.GetRequiredService<ILibraryService>();
            var fs = original.GetRequiredService<IFileSystem>();
            using var tx = conn.BeginTransaction();
            var cached = new PersistedDbResource.New(tx)
            {
                Data = image, ResourceIdentifierHash = image.xxHash3(), ExpiresAt = DateTimeOffset.UtcNow.AddDays(1),
            };
            var page = new NexusModsModPageMetadata.New(tx)
            {
                Name = "Ночной свет", Uid = uid, GameDomain = GameDomain.From("cyberpunk2077"),
                UpdatedAt = DateTimeOffset.UtcNow, DataUpdatedAt = DateTimeOffset.UtcNow, ThumbnailResourceId = cached.Id,
            };
            foreach (var i in new uint[] { 1, 2 })
            {
                var name = $"Вариант {i}";
                var path = Path.Combine(lab.Root.FullName, $"{Guid.NewGuid():D}.tmp");
                File.Move(VersionCatalogTests.Archive(lab.Root, name, $"1.{i}.0"), path);
                var metadata = new NexusModsFileMetadata.New(tx)
                {
                    Uid = new FileUid(FileId.From(60000 + i), game), ModPageId = page.Id, Name = name,
                    Version = $"1.{i}.0", UploadedAt = DateTimeOffset.UtcNow,
                    Size = Size.FromLong(new System.IO.FileInfo(path).Length),
                };
                var file = await library.AddLibraryFile(tx, fs.FromUnsanitizedFullPath(path));
                tx.Add(file.Id, NexusModsLibraryItem.FileMetadataId, metadata.Id);
                tx.Add(file.Id, NexusModsLibraryItem.ModPageMetadataId, page.Id);
                tx.Add(file.Id, DownloadedFile.DownloadPageUri, new Uri("https://example.invalid/temporary?key=fixture"));
                File.Delete(path);
            }
            await tx.Commit();
        }
        var before = NmaFixture.Digest(lab.Folder);
        await using var target = lab.Open();
        var api = target.GetRequiredService<INmaImportService>();
        var first = await api.PreviewAsync(lab.Source, null, default);
        first.Mods.Should().HaveCount(2).And.OnlyContain(m => m.Name == "Ночной свет" && m.Game == "Cyberpunk 2077");
        first.Mods.Select(m => m.DisplayFileName).Should().BeEquivalentTo(["Вариант 1", "Вариант 2"]);
        new NmaImportRow(first.Mods[0], _ => { }).Matches("Вариант 1").Should().BeTrue();
        first.Mods[0].ReadThumbnail.Should().BeSameAs(first.Mods[1].ReadThumbnail);
        (await first.Mods[0].ReadThumbnail!(default)).Should().Equal(image);
        await api.ConnectAsync(first, new([first.Mods[0].Id], []), null, default);
        var second = await api.PreviewAsync(lab.Source, null, default);
        second.Mods.Count(m => m.Status == NmaStatus.Existing).Should().Be(1);
        await api.ConnectAsync(second, new([second.Mods.Single(m => m.Selectable).Id], []), null, default);
        var db = target.GetRequiredService<IConnection>().Db;
        NexusModsModPageMetadata.FindByUid(db, uid).Should().ContainSingle();
        NexusModsLibraryItem.All(db).Select(x => x.FileMetadata.Version).Should().BeEquivalentTo(["1.1.0", "1.2.0"]);
        LibraryItem.All(db).Where(LibraryUserFilters.ShouldShow).Should().HaveCount(2);
        foreach (var item in NexusModsLibraryItem.All(db))
        {
            var uri = DownloadedFile.Load(db, item.Id).DownloadPageUri;
            uri.Host.Should().Be("www.nexusmods.com");
            uri.Query.Should().Contain($"file_id={item.FileMetadata.Uid.FileId}").And.NotContain("fixture");
        }
        var choices = await new VersionCatalog(target).ReadAsync(null, default);
        choices.Select(choice => choice.File.Info.Version).Should().BeEquivalentTo(["1.1.0", "1.2.0"]);
        LocalFile.All(db).Should().BeEmpty();
        NmaFixture.Digest(lab.Folder).Should().Equal(before);
    }

    [Fact]
    public async Task PreviewThenLinkProfilesOnceAndReadFromTheOriginalAfterRestart()
    {
        using var lab = new NmaFixture();
        await lab.Populate();
        var original = NmaFixture.Digest(lab.Folder);
        await using (var service = lab.Open())
        {
            var api = service.GetRequiredService<INmaImportService>();
            var conn = service.GetRequiredService<IConnection>();
            var manager = service.GetRequiredService<ILoadoutManager>();
            var first = await api.PreviewAsync(lab.Source, null, default);
            first.Profiles.Should().OnlyContain(p => p.Status == NmaStatus.GameRequired);
            first.Mods.Should().OnlyContain(m => m.Selectable);
            var game = NmaFixture.Game(service);
            var previous = await manager.CreateLoadout(game, "Ночной город");
            var gameFiles = NmaFixture.Digest(game.Locations[LocationId.Game].Path.ToString());
            var targetArchives = NmaFixture.Digest(Path.Combine(lab.Target, "Archives"));
            var tx = conn.Db.BasisTxId;
            var preview = await api.PreviewAsync(lab.Source, null, default);
            preview.Mods.Should().HaveCount(4);
            preview.Profiles.Should().HaveCount(2).And.OnlyContain(p => p.Selectable);
            preview.Mods.Select(m => m.Version).Should().Contain(["1.11.3", "1.11.4", "2.1.0", "3.8.2"]);
            preview.Profiles.Should().OnlyContain(p => p.Disabled == 1 && p.Rules == 3);
            conn.Db.BasisTxId.Should().Be(tx);
            LocalFile.All(conn.Db).Should().BeEmpty();

            var choice = new NmaSelection([], preview.Profiles.Select(p => p.Id).ToArray());
            preview.Review(choice).Required.Should().Be(2);
            var result = await api.ConnectAsync(preview, choice, null, default);
            result.Added.Should().Be(2);
            result.Profiles.Should().Contain("Ночной город (NMA)");
            NmaFixture.Digest(lab.Folder).Should().Equal(original);
            NmaFixture.Digest(Path.Combine(lab.Target, "Archives")).Should().Equal(targetArchives);
            NmaFixture.Digest(game.Locations[LocationId.Game].Path.ToString()).Should().Equal(gameFiles);
            Loadout.Load(conn.Db, previous.Id).Installation.LastSyncedLoadoutId.Value.Should().Be(previous.Id);
            UpdateDocument.FindByKey(conn.Db, "test/unrelated").Should().BeEmpty();

            foreach (var profile in Loadout.All(conn.Db).Where(p => p.Id != previous.Id))
            {
                var items = LoadoutItem.FindByLoadout(conn.Db, profile.Id).ToArray();
                var groups = items.Where(i => i.Contains(LibraryLinkedLoadoutItem.LibraryItem)).ToArray();
                groups.Should().HaveCount(2);
                var disabled = groups.Single(g => g.Contains(LoadoutItem.Disabled));
                var rule = LoadoutItemGroupPriority.FindByLoadout(conn.Db, profile.Id).Single(r => r.TargetId.Value == disabled.Id);
                rule.TargetId.Value.Should().Be(disabled.Id);
                rule.Priority.Value.Should().Be(456);
                var order = SortOrder.FindByLoadout(conn.Db, profile.Id).Single();
                order.ParentEntity.AsT0.Should().Be(profile.LoadoutId);
                SortOrderItem.FindByParentSortOrder(conn.Db, order.Id).Single().SortIndex.Should().Be(5);
                items.Should().NotContain(i => i.Contains(LoadoutOverridesGroup.OverridesFor));
                foreach (var item in items.Where(i => i.Contains(LoadoutItemWithTargetPath.TargetPath)))
                    LoadoutItemWithTargetPath.TargetPath.Get(item).Item1.Should().Be(profile.Id);
            }

            var again = await api.PreviewAsync(lab.Source, null, default);
            again.Mods.Count(m => m.Status == NmaStatus.Existing).Should().Be(2);
            again.Profiles.Should().OnlyContain(p => p.Status == NmaStatus.Existing);
            await FluentActions.Awaiting(() => api.ConnectAsync(preview, choice, null, default))
                .Should().ThrowAsync<NmaImportException>().Where(e => e.Reason == NmaFailure.Changed);
            var clone = await manager.CopyLoadout(Loadout.All(conn.Db).First(p => p.Id != previous.Id).LoadoutId);
            clone.Contains(UpdateDocument.Key).Should().BeFalse();

            // Only a separate, explicit sync may deploy the profile. The stub owns both
            // the game directory and its artificial user directories.
            var imported = Loadout.All(conn.Db).First(p => p.Contains(UpdateDocument.Key));
            var sync = game.GetGame().Synchronizer;
            await sync.Synchronize(imported);
            var gameMods = Path.Combine(game.Locations[LocationId.Game].Path.ToString(), "archive", "pc", "mod");
            Directory.EnumerateFiles(gameMods, "*.archive").Select(File.ReadAllText).Should().ContainSingle()
                .Which.Should().Be("После дождя-2.1.0");
            await sync.Synchronize(Loadout.Load(conn.Db, previous.Id));
            NmaFixture.Digest(game.Locations[LocationId.Game].Path.ToString()).Should().Equal(gameFiles);
            NmaFixture.Digest(lab.Folder).Should().Equal(original);
        }

        await using (var reopened = lab.Open())
        {
            var db = reopened.GetRequiredService<IConnection>().Db;
            var store = reopened.GetRequiredService<IFileStore>();
            var files = LocalFile.All(db).SelectMany(m => LibraryArchive.Load(db, m.Id).Children)
                .Select(c => c.AsLibraryFile()).ToArray();
            files.Should().HaveCount(3);
            foreach (var file in files)
            {
                (await store.HaveFile(file.Hash)).Should().BeTrue();
                (await store.Load(file.Hash)).Length.Should().Be((int)file.Size.Value);
                await using var stream = await store.GetFileStream(file.Hash);
                stream.ReadByte().Should().BeGreaterThan(-1);
            }
            var extracted = await store.ExtractFiles(files.Select(f => f.Hash));
            extracted.Count.Should().Be(3);
            reopened.GetRequiredService<NexusMods.Abstractions.GC.IGarbageCollectorRunner>().Run();
        }
        NmaFixture.Digest(lab.Folder).Should().Equal(original);
    }

    [Fact]
    public async Task RejectsWrongLockedChangedAndIncompleteSourcesAndCancelsBeforeWriting()
    {
        using var lab = new NmaFixture();
        await lab.Populate();
        await using var service = lab.Open();
        var api = service.GetRequiredService<INmaImportService>();
        var conn = service.GetRequiredService<IConnection>();
        var tx = conn.Db.BasisTxId;
        Task<NmaPreview> Preview(string folder) => api.PreviewAsync(new NmaSource(folder, []), null, default);

        await FluentActions.Awaiting(() => Preview(lab.Target)).Should().ThrowAsync<NmaImportException>()
            .Where(e => e.Reason == NmaFailure.SameLocation);
        await FluentActions.Awaiting(() => Preview(Path.Combine(lab.Folder, "absent"))).Should()
            .ThrowAsync<NmaImportException>().Where(e => e.Reason == NmaFailure.InvalidSource);
        var db = Path.Combine(lab.Folder, "MnemonicDB.rocksdb");
        using (File.Open(Path.Combine(db, "LOCK"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await FluentActions.Awaiting(() => Preview(db)).Should().ThrowAsync<NmaImportException>()
                .Where(e => e.Reason == NmaFailure.InUse);
        var baseline = await Preview(db);
        var all = new NmaSelection(baseline.Mods.Select(m => m.Id).ToArray(), []);
        using var cancel = new CancellationTokenSource();
        var progress = new CancelOnVerification(cancel);
        await FluentActions.Awaiting(() => api.ConnectAsync(baseline, all, progress, cancel.Token))
            .Should().ThrowAsync<OperationCanceledException>();
        await FluentActions.Awaiting(() => api.ConnectAsync(baseline, new([], []), null, default))
            .Should().ThrowAsync<NmaImportException>().Where(e => e.Reason == NmaFailure.InvalidSelection);
        var archives = Directory.GetFiles(lab.Archives, "*.nx");
        // A data block can change without changing the table of contents or file stamp.
        // This must fail verification before any selected file is linked.
        var damaged = archives.MinBy(path => new System.IO.FileInfo(path).Length)!;
        var modified = File.GetLastWriteTimeUtc(damaged);
        using (var stream = File.Open(damaged, FileMode.Open, FileAccess.ReadWrite))
        {
            var header = HeaderParser.ParseHeader(new FromStreamProvider(stream));
            var offset = (long)header.BlockOffsets[0];
            stream.Position = offset;
            var value = stream.ReadByte();
            stream.Position = offset;
            stream.WriteByte((byte)(value ^ 1));
        }
        File.SetLastWriteTimeUtc(damaged, modified);
        await FluentActions.Awaiting(() => api.ConnectAsync(baseline, all, null, default))
            .Should().ThrowAsync<NmaImportException>().Where(e => e.Reason == NmaFailure.Damaged);
        conn.Db.BasisTxId.Should().Be(tx);
        foreach (var file in archives) File.WriteAllText(file, "broken");
        await FluentActions.Awaiting(() => api.ConnectAsync(baseline, all, null, default))
            .Should().ThrowAsync<NmaImportException>().Where(e => e.Reason == NmaFailure.Changed);
        var broken = await Preview(lab.Folder);
        broken.Unreadable.Should().Be(archives.Length);
        broken.Mods.Should().OnlyContain(m => m.Status == NmaStatus.Missing);
        conn.Db.BasisTxId.Should().Be(tx);
    }

    private sealed class CancelOnVerification(CancellationTokenSource cancellation) : IProgress<NmaProgress>
    {
        public void Report(NmaProgress value)
        {
            if (value.Stage == NmaStage.Verify) cancellation.Cancel();
        }
    }

    [Fact]
    public async Task OriginalSettingsCanPointToSeparateDatabaseAndArchiveFolders()
    {
        using var lab = new NmaFixture();
        await lab.Populate();
        var db = Path.Combine(lab.Root.FullName, "Отдельная база");
        var files = Path.Combine(lab.Root.FullName, "Хранилище");
        var more = Directory.CreateDirectory(Path.Combine(lab.Root.FullName, "Ещё архивы"));
        Directory.Move(Path.Combine(lab.Folder, "MnemonicDB.rocksdb"), db);
        Directory.Move(lab.Archives, files);
        var moved = Directory.EnumerateFiles(files, "*.nx").First();
        File.Move(moved, Path.Combine(more.FullName, Path.GetFileName(moved)));
        var config = Directory.CreateDirectory(Path.Combine(lab.Source.Folder, "Configs"));
        File.WriteAllText(Path.Combine(config.FullName, $"{typeof(DataModelSettings).FullName}.json"),
            JsonSerializer.Serialize(new DataModelSettings
            {
                MnemonicDBPath = new ConfigurablePath(null, db),
                ArchiveLocations = [new ConfigurablePath(null, files), new ConfigurablePath(null, more.FullName)],
            }));
        var original = NmaFixture.Digest(db);
        await using var target = lab.Open();
        var api = target.GetRequiredService<INmaImportService>();
        var plan = await api.PreviewAsync(lab.Source, null, default);
        plan.Source.Archives.Should().BeEquivalentTo([files, more.FullName]);
        plan.Mods.Should().HaveCount(4).And.OnlyContain(m => m.Status == NmaStatus.Ready);
        var result = await api.ConnectAsync(plan, new NmaSelection(plan.Mods.Select(m => m.Id).ToArray(), []), null, default);
        result.Added.Should().Be(4);
        NmaFixture.Digest(db).Should().Equal(original);
    }

    [Fact]
    public async Task LinkOnlyOneVersionAndRepairLinksAfterArchivesMove()
    {
        using var lab = new NmaFixture();
        await lab.Populate();
        await using var service = lab.Open();
        var api = service.GetRequiredService<INmaImportService>();
        var conn = service.GetRequiredService<IConnection>();
        var plan = await api.PreviewAsync(lab.Source, null, default);
        var chosen = plan.Mods.Single(m => m.Version == "1.11.4");
        var selection = new NmaSelection([chosen.Id], []);
        var result = await api.ConnectAsync(plan, selection, null, default);
        result.Added.Should().Be(1);
        result.Profiles.Should().BeEmpty();
        var item = LocalFile.All(conn.Db).Single();
        var hash = LibraryArchive.Load(conn.Db, item.Id).Children.Single().AsLibraryFile().Hash;
        var store = service.GetRequiredService<NxFileStore>();
        (await store.HaveFile(hash)).Should().BeTrue();

        var moved = Path.Combine(lab.Root.FullName, "Перенесённые архивы");
        Directory.Move(lab.Archives, moved);
        (await store.HaveFile(hash)).Should().BeFalse();
        var source = lab.Source with { Archives = [moved] };
        var repair = await api.PreviewAsync(source, null, default);
        repair.Mods.Single(m => m.Id == chosen.Id).Status.Should().Be(NmaStatus.Repair);
        (await api.ConnectAsync(repair, selection, null, default)).Repaired.Should().Be(1);
        LocalFile.All(conn.Db).Single().Id.Should().Be(item.Id);
        (await store.HaveFile(hash)).Should().BeTrue();
        (await api.PreviewAsync(source, null, default)).Mods.Single(m => m.Id == chosen.Id).Status.Should().Be(NmaStatus.Existing);
    }
}
