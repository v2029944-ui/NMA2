using System.IO.Compression;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Networking.NexusWebApi.UpdateFilters;
using NexusMods.Sdk.NexusModsApi;
using NexusMods.Sdk.Jobs;
using NexusMods.Networking.HttpDownloader;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.App.UI.Workbench;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Games;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

public class VersionCatalogTests(IServiceProvider services)
{
    [Theory]
    [InlineData("TweakXL-4197-1-11-4-1751245300.zip", "TweakXL", "1.11.4")]
    [InlineData("Подсветка v1.3.2.7z", "Подсветка", "1.3.2")]
    [InlineData("Night 4K 2.13.4.zip", "Night 4K", "2.13.4")]
    [InlineData("City v1.0.1 RU.zip", "City RU", "1.0.1")]
    [InlineData("A character 2077.zip", "A character 2077", "")]
    [InlineData("Mистические огни.zip", "Mистические огни", "")]
    public void RecognizesArchiveNames(string input, string name, string version)
    {
        var data = ModDetails.FromName(input);
        data.Name.Should().Be(name);
        data.Version.Should().Be(version);
    }

    [Fact]
    public void DoesNotMistakeOtherLanguagesResolutionsPagesOrPreviewsForAnUpdate()
    {
        var current = ModDetails.FromName("Мод 4K v1.9.0 RU.zip");
        ModDetails.FromName("Мод 4K v1.11.0 RU.zip").NewerThan(current).Should().BeTrue();
        ModDetails.FromName("Мод 2K v2.0.0 RU.zip").NewerThan(current).Should().BeFalse();
        ModDetails.FromName("Мод 4K v1.11.0 EN.zip").NewerThan(current).Should().BeFalse();
        ModDetails.FromName("Мод 4K v1.11.0-beta RU.zip").NewerThan(current).Should().BeFalse();
        ModDetails.FromName("TweakXL-3145-1-11-4-1751320000.zip")
            .NewerThan(ModDetails.FromName("TweakXL-4197-1-11-3-1750300000.zip")).Should().BeFalse();
        ModDetails.FromPage("1", "Стекло", "Стекло 2K", "1.5.6")
            .NewerThan(ModDetails.FromPage("1", "Стекло", "Стекло 4K", "1.5.5")).Should().BeFalse();
    }

    [Fact]
    public void UsesManifestIdAndNotOnlyTheDisplayName()
    {
        var one = ModDetails.Manifest(Encoding.UTF8.GetBytes("""{"UniqueID":"Example.Lights","Name":"Фонари","Version":"1.0.0"}"""),
            "Mods/Example/manifest.json", "file.zip")!;
        var two = ModDetails.Manifest(Encoding.UTF8.GetBytes("""{"uniqueid":"example.Lights","Name":"Ночь","Version":"1.1.0"}"""),
            "Mod/manifest.json", "changed.zip")!;
        two.NewerThan(one).Should().BeTrue();
        var red = ModDetails.Manifest(Encoding.UTF8.GetBytes("""{"name":"Фонари","version":"2.0.0"}"""),
            "mods/Example/info.json", "file.zip")!;
        red.NewerThan(one).Should().BeFalse();
        red.Name.Should().Be("Фонари");
    }

    [Fact]
    public void BrowserDownloadsAreMatchedToTheOfferedFile()
    {
        const string archive = "TweakXL-4197-1-11-4-1751245300.zip";
        ModDetails.MatchesDownload(archive, 1100, 4197, "TweakXL", "1.11.4", 1100).Should().BeTrue();
        ModDetails.MatchesDownload(archive, 1100, 4197, "TweakXL", "1.11.3", 1100).Should().BeFalse();
        ModDetails.MatchesDownload(archive, 1100, 4197, "TweakXL 4K", "1.11.4", 1100).Should().BeFalse();
        ModDetails.MatchesDownload(archive, 1100, 1, "TweakXL", "1.11.4", 1100).Should().BeFalse();
        ModDetails.MatchesDownload(archive, 1000, 4197, "TweakXL", "1.11.4", 1100).Should().BeFalse();
    }

    [Fact]
    public async Task CachedNexusDataMatchesExactLocalFilesAndSupportsABrowserDownload()
    {
        var root = Directory.CreateTempSubdirectory("NMA2-linked-");
        try
        {
            var catalog = new VersionCatalog(services);
            var manager = services.GetRequiredService<ILoadoutManager>();
            var conn = services.GetRequiredService<IConnection>();
            var installation = services.GetRequiredService<IGameRegistry>().LocateGameInstallations()
                .Single(x => x.LocatorResult.Locator is UniversalStubbedGameLocator<Cyberpunk2077Game>);
            var profile = await manager.CreateLoadout(installation, "Скачано вручную");
            var nexusGame = installation.Game.NexusModsGameId.Value;
            const uint page = 95123;
            var old = Archive(root, "Test Lights", "1.11.3", "link-test");
            var newer = Archive(root, "Test Lights", "1.11.4", "link-test");
            string Rename(string path, string name)
            {
                var to = Path.Combine(root.FullName, name);
                File.Move(path, to);
                return to;
            }
            old = Rename(old, "Test Lights-95123-1-11-3-1751245300.zip");
            newer = Rename(newer, "Test Lights-95123-1-11-4-1751320000.zip");
            var first = (await catalog.AddArchivesAsync([old], default)).Single();
            await manager.InstallItem(LibraryItem.Load(conn.Db, first.Id), profile.LoadoutId);
            async Task<ModChoice> Find() => (await catalog.ReadAsync(profile.LoadoutId, default)).Single(x => x.File.Id == first.Id);
            (await Find()).File.PageId.Should().BeNull();
            catalog.PageUri((await Find()).File, profile.LoadoutId)!.AbsoluteUri.Should().Be("https://www.nexusmods.com/cyberpunk2077/mods/95123");

            using var tx = conn.BeginTransaction();
            var mod = new NexusModsModPageMetadata.New(tx)
            {
                Name = "Test Lights",
                Uid = new ModUid(ModId.From(page), nexusGame),
                GameDomain = GameDomain.From("cyberpunk2077"),
                UpdatedAt = DateTimeOffset.UtcNow,
                DataUpdatedAt = DateTimeOffset.UtcNow,
            };
            NexusModsFileMetadata.New AddMeta(string name, string version, string path, uint id, long seconds) => new(tx)
            {
                Uid = new FileUid(FileId.From(id), nexusGame),
                ModPageId = mod.Id,
                Name = name,
                UploadedAt = DateTimeOffset.FromUnixTimeSeconds(seconds),
                Version = version,
                Size = NexusMods.Paths.Size.FromLong(new FileInfo(path).Length),
            };
            var fromMeta = AddMeta("Test Lights", "1.11.3", old, 900001, 1751245300);
            var toMeta = AddMeta("Test Lights", "1.11.4", newer, 900002, 1751320000);
            AddMeta("Test Lights 4K", "2.0.0", newer, 900003, 1751330000);
            var commit = await tx.Commit();
            var offer = await Find();
            offer.File.MetadataId.Should().Be(commit.Remap(fromMeta).Id);
            offer.Download.Should().NotBeNull();
            offer.Download!.Value.Id.Should().Be(commit.Remap(toMeta).Id);
            offer.HasUpdate(profile.LoadoutId).Should().BeTrue();
            var filters = services.GetRequiredService<IModUpdateFilterService>();
            await filters.HideFileAsync(offer.Download.Value.Uid);
            (await Find()).Download.Should().BeNull();
            await filters.ShowFileAsync(offer.Download.Value.Uid);
            var wrong = () => catalog.AddArchivesAsync([old], default, expected: offer.Download);
            await wrong.Should().ThrowAsync<VersionMismatchException>();
            var saved = (await catalog.AddArchivesAsync([newer], default, expected: offer.Download)).Single();
            saved.MetadataId.Should().Be(commit.Remap(toMeta).Id);
            (await catalog.AddArchivesAsync([newer], default, expected: offer.Download)).Single().Id.Should().Be(saved.Id);
            var waiting = await Find();
            waiting.Download.Should().BeNull();
            waiting.Next!.Id.Should().Be(saved.Id);
            await catalog.UpdateAsync(waiting.File, saved, profile.LoadoutId, offer.Download, default);
            (await catalog.RemoveOldAsync([waiting], default)).Should().Be(1);
            File.Exists(old).Should().BeTrue();
            File.Exists(newer).Should().BeTrue();
            LibraryLinkedLoadoutItem.FindByLibraryItem(conn.Db, saved.Id).Single().AsLoadoutItem().LoadoutId.Should().Be(profile.LoadoutId);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ThumbnailDecodingRejectsInvalidInput()
    {
        Action empty = () => ModArtwork.Thumbnail([]);
        Action corrupt = () => ModArtwork.Thumbnail([1, 2, 3, 4]);
        Action huge = () => ModArtwork.Thumbnail(new byte[8_388_609]);
        empty.Should().Throw<InvalidDataException>();
        corrupt.Should().Throw<InvalidDataException>();
        huge.Should().Throw<InvalidDataException>();
        var thumb = ModArtwork.Thumbnail(VersionArt.Cover(2));
        using var image = SkiaSharp.SKBitmap.Decode(thumb);
        image.Width.Should().Be(256);
        image.Height.Should().Be(144);
    }

    [Fact]
    public async Task ReadsFomodInfoAndOnlyUsesAnEmbeddedModuleImage()
    {
        var root = Directory.CreateTempSubdirectory("nma2-fomod-");
        try
        {
            string Build(string name, string version, string image)
            {
                var path = Path.Combine(root.FullName, $"{name} v{version}.zip");
                using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
                var metadata = $"<fomod><Name>Город</Name><Author>Author</Author><Version MachineVersion='1'>{version}</Version></fomod>";
                using (var info = zip.CreateEntry("City/FOMOD/Info.xml").Open()) info.Write(Encoding.UTF8.GetBytes(metadata));
                using (var config = zip.CreateEntry("City/fomod/ModuleConfig.xml").Open())
                    config.Write(Encoding.UTF8.GetBytes($"<config><moduleImage path='{image}' /></config>"));
                using (var png = zip.CreateEntry("City/images/city.png").Open()) png.Write(VersionArt.Cover(0));
                return path;
            }
            var files = await new VersionCatalog(services).AddArchivesAsync(
                [Build("City", "1.0", @"images\city.png"), Build("City", "1.1", "images/city.png"),
                    Build("City HD", "2.0", "../images/city.png")], default);
            files[0].Info.Name.Should().Be("Город");
            files[0].Info.Version.Should().Be("1.0");
            files[0].Info.Cover.HasValue.Should().BeTrue();
            files[1].Info.NewerThan(files[0].Info).Should().BeTrue();
            files[2].Info.NewerThan(files[0].Info).Should().BeFalse();
            files[2].Info.Cover.HasValue.Should().BeFalse();
        }
        finally { root.Delete(recursive: true); }
    }

    private sealed class Transfer(byte[] content, bool wait) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get)
            {
                ++Requests;
                Started.TrySetResult();
                if (wait) await Task.Delay(TimeSpan.FromSeconds(10), token);
            }
            var payload = new ByteArrayContent(request.Method == HttpMethod.Head ? [] : content);
            payload.Headers.ContentLength = content.Length;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = payload };
        }
    }

    private sealed class ProgressRecorder : IProgress<(long Bytes, long Total)>
    {
        public (long Bytes, long Total) Last { get; private set; }
        public void Report((long Bytes, long Total) value) => Last = value;
    }

    [Theory]
    [InlineData("success", 801001)]
    [InlineData("cancel", 801002)]
    [InlineData("mismatch", 801003)]
    public async Task DownloadRunsOnceAndOnlyCompleteMatchingFilesEnterLibrary(string mode, uint number)
    {
        var root = Directory.CreateTempSubdirectory("NMA2-http-");
        try
        {
            var data = await File.ReadAllBytesAsync(Archive(root, "Mock", "2.1", "web"));
            var api = new Transfer(data, mode == "cancel");
            using var client = new HttpClient(api);
            var conn = services.GetRequiredService<IConnection>();
            using var tx = conn.BeginTransaction();
            var game = NexusModsGameId.From(3333);
            var page = new NexusModsModPageMetadata.New(tx)
            {
                Name = "Mock",
                Uid = new ModUid(ModId.From(number), game),
                GameDomain = GameDomain.From("cyberpunk2077"),
                UpdatedAt = DateTimeOffset.UtcNow,
                DataUpdatedAt = DateTimeOffset.UtcNow,
            };
            var metadata = new NexusModsFileMetadata.New(tx)
            {
                Uid = new FileUid(FileId.From(number), game),
                ModPageId = page.Id,
                Name = "Mock",
                UploadedAt = DateTimeOffset.UtcNow,
                Version = "2.1",
                Size = Size.FromLong(data.Length + (mode == "mismatch" ? 1 : 0)),
            };
            var committed = await tx.Commit();
            var remote = committed.Remap(metadata);
            await using var destination = services.GetRequiredService<TemporaryFileManager>().CreateFile();
            var download = new HttpDownloadJob
            {
                Client = client,
                Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
                Uri = new Uri("https://example.invalid/archive"),
                DownloadPageUri = new Uri("https://example.invalid/fixture"),
                Destination = destination,
            };
            var transfer = services.GetRequiredService<IJobMonitor>().Begin<HttpDownloadJob, AbsolutePath>(download);
            var job = NexusModsDownloadJob.Create(services, transfer, remote);
            var catalog = new VersionCatalog(services);
            var report = new ProgressRecorder();
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var saving = catalog.SaveDownloadAsync(job, cancel.Token, report);
            await api.Started.Task.WaitAsync(TimeSpan.FromSeconds(4));
            if (mode == "success")
            {
                var saved = await saving;
                saved.MetadataId.Should().Be(remote.Id);
                saved.Info.Version.Should().Be("2.1");
                saved.Bytes.Should().Be(data.Length);
                report.Last.Should().Be(((long)data.Length, (long)data.Length));
                saved.Unused.Should().BeTrue();
            }
            else
            {
                Func<Task> finish = () => saving.WaitAsync(TimeSpan.FromSeconds(4));
                if (mode == "cancel")
                {
                    await cancel.CancelAsync();
                    await finish.Should().ThrowAsync<OperationCanceledException>();
                }
                else await finish.Should().ThrowAsync<InvalidDataException>();
                NexusModsLibraryItem.FindByFileMetadata(conn.Db, remote).Should().BeEmpty();
            }
            api.Requests.Should().Be(1);
        }
        finally { root.Delete(recursive: true); }
    }

    internal static string Archive(DirectoryInfo root, string title, string version, string key = "lights", byte[]? cover = null)
    {
        var path = Path.Combine(root.FullName, $"{title} v{version}.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var entry = zip.CreateEntry($"archive/pc/mod/{key}.archive").Open())
            entry.Write(Encoding.UTF8.GetBytes(title + "-" + version));
        if (cover != null)
        {
            using var image = zip.CreateEntry("preview.png").Open();
            image.Write(cover);
        }
        return path;
    }

    [Fact]
    public async Task UpdatingAProfilePreservesItsDisabledStateOrderAndSnapshotAndOnlyReclaimsUnusedVersions()
    {
        var root = Directory.CreateTempSubdirectory("NMA2-versions-");
        try
        {
            var library = services.GetRequiredService<ILibraryService>();
            var catalog = new VersionCatalog(services);
            var manager = services.GetRequiredService<ILoadoutManager>();
            var conn = services.GetRequiredService<IConnection>();
            var installation = services.GetRequiredService<IGameRegistry>().LocateGameInstallations()
                .Single(x => x.LocatorResult.Locator is UniversalStubbedGameLocator<Cyberpunk2077Game>);
            var profile = await manager.CreateLoadout(installation, "Версии");
            var original = Archive(root, "Вечер", "1.9.3");
            var replacement = Archive(root, "Вечер", "1.11.4");
            var unrelated = Archive(root, "Город", "2.0", "city");
            var items = await catalog.AddArchivesAsync([original, replacement, unrelated], default);
            var first = items[0];
            var next = items[1];
            var result = await manager.InstallItem(LibraryItem.Load(conn.Db, first.Id), profile.LoadoutId);
            var installed = result.LoadoutItemGroup!.Value;
            await manager.InstallItem(LibraryItem.Load(conn.Db, items[2].Id), profile.LoadoutId);
            using (var tx = conn.BeginTransaction())
            {
                tx.Add(installed.Id, LoadoutItem.Disabled, Null.Instance);
                await tx.Commit();
            }
            var priority = LoadoutItemGroupPriority.FindByTarget(conn.Db, installed.Id).Single().Priority;
            var actions = new ProfileActions(services);
            var point = await actions.SaveAsync(profile.LoadoutId, "До обновления", default);
            var current = (await catalog.ReadAsync(profile.LoadoutId, default)).Single(x => x.File.Id == first.Id);
            current.Next!.Id.Should().Be(next.Id);
            current.CanClean.Should().BeFalse();
            current.File.CanReleaseAfter(profile.LoadoutId).Should().BeFalse();
            (await catalog.RemoveOldAsync([current], default)).Should().Be(0);

            var cancel = () => catalog.UpdateAsync(current.File, next, profile.LoadoutId, null, new CancellationToken(true));
            await cancel.Should().ThrowAsync<OperationCanceledException>();
            var unrelatedUpdate = () => catalog.UpdateAsync(current.File, items[2], profile.LoadoutId, null, default);
            await unrelatedUpdate.Should().ThrowAsync<InvalidDataException>();
            LoadoutItemGroup.Load(conn.Db, installed.Id).IsValid().Should().BeTrue();

            await catalog.UpdateAsync(current.File, next, profile.LoadoutId, null, default);
            var active = LibraryLinkedLoadoutItem.FindByLibraryItem(conn.Db, next.Id).Single().AsLoadoutItem();
            active.LoadoutId.Should().Be(profile.LoadoutId);
            active.Contains(LoadoutItem.Disabled).Should().BeTrue();
            active.ParentId.Should().Be(installed.AsLoadoutItem().ParentId);
            LoadoutItemGroupPriority.FindByTarget(conn.Db, active.Id).Single().Priority.Should().Be(priority);
            LibraryLinkedLoadoutItem.FindByLibraryItem(conn.Db, first.Id).Single().AsLoadoutItem().LoadoutId.Should().Be(point);
            (await catalog.RemoveOldAsync([current], default)).Should().Be(0);
            var remove = () => library.RemoveLibraryItems([LibraryItem.Load(conn.Db, first.Id)]);
            await remove.Should().ThrowAsync<InvalidOperationException>();

            await actions.DeleteCheckpointAsync(point);
            var stale = (await catalog.ReadAsync(profile.LoadoutId, default)).Single(x => x.File.Id == first.Id);
            stale.CanClean.Should().BeTrue();
            var second = await manager.CreateLoadout(installation, "Другая сборка");
            var secondGroup = (await manager.InstallItem(LibraryItem.Load(conn.Db, first.Id), second.LoadoutId)).LoadoutItemGroup!.Value;
            (await catalog.RemoveOldAsync([stale], default)).Should().Be(0);
            await manager.RemoveItems([secondGroup.LoadoutItemGroupId]);
            (await catalog.RemoveOldAsync([stale, stale], default)).Should().Be(1);
            (await catalog.RemoveOldAsync([stale], default)).Should().Be(0);
            File.Exists(original).Should().BeTrue();
            File.Exists(replacement).Should().BeTrue();
            LibraryItem.Load(conn.Db, first.Id).IsValid().Should().BeFalse();
            LibraryItem.Load(conn.Db, next.Id).IsValid().Should().BeTrue();
            LibraryItem.Load(conn.Db, items[2].Id).IsValid().Should().BeTrue();
        }
        finally { root.Delete(recursive: true); }
    }
}
