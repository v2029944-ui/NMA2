using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.CLI.Types.IpcHandlers;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.NexusModsApi;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class NexusUpdateFlowTests(IServiceProvider services)
{
    private sealed class Fixture(IServiceProvider real) : IServiceProvider
    {
        internal readonly Dictionary<Type, object> Overrides = new();
        public object? GetService(Type type) => type == typeof(IServiceProvider) ? this : Overrides.GetValueOrDefault(type) ?? real.GetService(type);
    }

    internal sealed class Browser : IOSInterop
    {
        internal Action<Uri>? Open;
        public void OpenUri(Uri uri) => (Open ?? throw new InvalidOperationException("Unexpected web request"))(uri);
        public AbsolutePath GetRunningExecutablePath(out string path) => throw new NotSupportedException();
        public void OpenFile(AbsolutePath path) => throw new NotSupportedException();
        public void OpenDirectory(AbsolutePath path) => throw new NotSupportedException();
        public void OpenFileInDirectory(AbsolutePath path) => throw new NotSupportedException();
        public ValueTask<FileSystemMount[]> GetFileSystemMounts(CancellationToken token) => throw new NotSupportedException();
        public ValueTask<FileSystemMount?> GetFileSystemMount(AbsolutePath path, CancellationToken token) => throw new NotSupportedException();
        public ValueTask RegisterUriSchemeHandler(string scheme, bool setAsDefaultHandler, CancellationToken token) =>
            throw new NotSupportedException();
    }

    private sealed class Site(bool premium, uint page, uint game, uint first, uint latest, int oldSize, byte[] archive)
        : HttpMessageHandler
    {
        internal int PageRequests, FileLists, LinkRequests, Downloads, Notes;
        internal bool Withdraw;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var url = message.RequestUri!;
            if (url.Host == "staticdelivery.nexusmods.com")
            {
                message.Headers.Contains("apikey").Should().BeFalse();
                message.Headers.Authorization.Should().BeNull();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            if (url.Host == "download.invalid")
            {
                message.Headers.Contains("apikey").Should().BeFalse();
                message.Headers.Authorization.Should().BeNull();
                if (message.Method == HttpMethod.Get) Downloads++;
                var data = new ByteArrayContent(message.Method == HttpMethod.Head ? [] : archive);
                data.Headers.ContentLength = archive.Length;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = data });
            }

            url.Host.Should().Be("api.nexusmods.com");
            message.Headers.GetValues("Application-Name").Single().Should().Be("NMA2");
            message.Headers.GetValues("Application-Version").Single().Should().NotBeNullOrWhiteSpace();
            message.Headers.GetValues("apikey").Single().Should().Be("personal-fixture-only");
            message.Headers.Authorization.Should().BeNull();
            var root = $"/v1/games/cyberpunk2077/mods/{page}";
            if (url.AbsolutePath == "/v1/users/validate.json")
                return Json($$"""{"user_id":991,"name":"Preview","is_premium":{{(premium ? "true" : "false")}}}""");
            if (url.AbsolutePath == "/v1/games/cyberpunk2077/mods/updated.json") return Json("[]");
            if (url.AbsolutePath == root + ".json")
            {
                PageRequests++;
                return Json($$"""{"domain_name":"cyberpunk2077","mod_id":{{page}},"game_id":{{game}},"name":"Nova","updated_timestamp":1751500000,"picture_url":"https://staticdelivery.nexusmods.com/mods/example.png"}""");
            }
            if (url.AbsolutePath == root + "/changelogs.json")
            {
                Notes++;
                return Json("""{"1.0":["First"],"1.1.4":["Bug fix &amp; translations","  "],"2.0":[]}""");
            }
            if (url.AbsolutePath == root + "/files.json")
            {
                FileLists++;
                var category = Withdraw ? "ARCHIVED" : "MAIN";
                return Json($$"""
                    {"files":[
                      {"file_id":{{first}},"name":"Nova","version":"1.1.3","uploaded_timestamp":1751245300,"size_in_bytes":{{oldSize}},"category_name":"OLD_VERSION"},
                      {"file_id":{{latest}},"name":"Nova","version":"1.1.4","uploaded_timestamp":1751320000,"size_in_bytes":"{{archive.Length}}","category_name":"{{category}}"},
                      {"file_id":{{latest + 1}},"name":"Nova","version":"9.9.9","uploaded_timestamp":1751420000,"category_name":"ARCHIVED"}
                    ]}
                    """);
            }
            if (url.AbsolutePath == $"{root}/files/{latest}/download_link.json")
            {
                LinkRequests++;
                if (premium) url.Query.Should().BeEmpty();
                else url.Query.Should().Contain("key=browser-only").And.Contain("expires=");
                return Json("""[{"name":"Test","short_name":"test","URI":"https://download.invalid/file.zip"}]""");
            }
            throw new InvalidOperationException($"Unexpected request for {url.AbsolutePath}");
        }

        private static Task<HttpResponseMessage> Json(string value) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(value, Encoding.UTF8, "application/json") });
    }

    [Theory]
    [InlineData(true, 92661u)]
    [InlineData(false, 92662u)]
    public async Task PersonalKeyThroughRestToAllProfilesAndCleanup(bool premium, uint page)
    {
        var dir = Directory.CreateTempSubdirectory("NMA2-flow-");
        try
        {
            var game = services.GetRequiredService<IGameRegistry>().LocateGameInstallations()
                .Single(x => x.LocatorResult.Locator is UniversalStubbedGameLocator<Cyberpunk2077Game>);
            var gameId = game.Game.NexusModsGameId.Value;
            var db = services.GetRequiredService<IConnection>();
            var manager = services.GetRequiredService<ILoadoutManager>();
            var a = await manager.CreateLoadout(game, "Основной");
            var b = await manager.CreateLoadout(game, "Тестовый");
            var old = Path.Combine(dir.FullName, $"Nova-{page}-1-1-3-1751245300.zip");
            File.Move(VersionCatalogTests.Archive(dir, "Nova", "1.1.3", "nova"), old);
            var archive = await File.ReadAllBytesAsync(VersionCatalogTests.Archive(dir, "Nova", "1.1.4", "nova", VersionArt.Cover(0)));
            var first = page * 10;
            var latest = first + 1;
            var site = new Site(premium, page, gameId.Value, first, latest, (int)new FileInfo(old).Length, archive);
            using var http = new NexusServiceClient(site);
            using var contentClient = new HttpClient(site, disposeHandler: false);
            var browser = new Browser();
            var oauth = new OAuth(services.GetRequiredService<IJobMonitor>(), services.GetRequiredService<ILogger<OAuth>>(),
                http, services.GetRequiredService<IIDGenerator>(), browser);
            var session = new NexusSession(new NexusAccountTests.TestVault(), http, oauth, TimeProvider.System);
            using var login = new LoginManager(db, session, oauth, services.GetRequiredService<ILogger<LoginManager>>());
            var api = new NexusApiClient(services.GetRequiredService<ILogger<NexusApiClient>>(), session, http,
                services.GetRequiredService<IGraphQlClient>());
            var local = new Fixture(services);
            local.Overrides[typeof(HttpClient)] = contentClient;
            local.Overrides[typeof(IOSInterop)] = browser;
            local.Overrides[typeof(ILoginManager)] = login;
            local.Overrides[typeof(INexusApiClient)] = api;
            local.Overrides[typeof(NexusDownloadQueue)] = new NexusDownloadQueue();
            var nexus = new NexusModsLibrary(local);
            local.Overrides[typeof(NexusModsLibrary)] = nexus;
            using var updateService = ActivatorUtilities.CreateInstance<ModUpdateService>(local);
            local.Overrides[typeof(IModUpdateService)] = updateService;
            var catalog = new VersionCatalog(local);
            await login.ConnectPersonalAsync("personal-fixture-only", false);
            catalog.DirectDownload.Should().Be(premium);
            var item = (await catalog.AddArchivesAsync([old], default)).Single();
            foreach (var profile in new[] { a, b })
                await manager.InstallItem(LibraryItem.Load(db.Db, item.Id), profile.LoadoutId);
            var status = await catalog.CheckOnlineAsync(a.LoadoutId, default);
            status.Status.Should().Be(NexusMods.Networking.ModUpdates.CacheUpdaterResultStatus.Ok);
            status.Missing.Should().Be(0);
            var mod = await nexus.GetOrAddModPage(ModId.From(page), gameId);
            mod.ThumbnailUri.Value.AbsoluteUri.Should().Be("https://staticdelivery.nexusmods.com/mods/example.png");
            mod.Files.Should().HaveCount(3);
            var choice = (await catalog.ReadAsync(a.LoadoutId, default)).Single(c => c.File.Id == item.Id);
            choice.Download!.Value.Uid.FileId.Value.Should().Be(latest);
            choice.Installations.Should().HaveCount(2);
            var lookup = await catalog.LookupAsync(a.LoadoutId, $"https://www.nexusmods.com/cyberpunk2077/mods/{page}?tab=files", default);
            lookup.Name.Should().Be("Nova");
            var known = lookup.Files.Single(f => f.Number == first);
            await catalog.BindPageAsync(choice.File, a.LoadoutId, known);
            var linked = (await catalog.ReadAsync(a.LoadoutId, default)).Single(c => c.File.Id == item.Id);
            linked.File.ManualMetadata.Should().Be(known.Id.Value);
            linked.File.Info.Version.Should().Be("1.1.3");
            var notes = await catalog.NotesAsync(linked.File, default);
            notes.First().Should().Be(new VersionNotes("1.1.4", "•  Bug fix & translations"));
            (await catalog.NotesAsync(linked.File, default)).Should().BeEquivalentTo(notes);
            site.Notes.Should().Be(1);
            await catalog.BindPageAsync(linked.File, a.LoadoutId, null);
            choice = (await catalog.ReadAsync(a.LoadoutId, default)).Single(c => c.File.Id == item.Id);
            choice.File.ManualMetadata.Should().BeNull();

            var config = new BatchOptions(a.LoadoutId, premium, true, []);
            await FluentActions.Awaiting(() => catalog.UpdateBatchAsync([choice], true, false, default,
                    (_, _, _, _) => throw new OperationCanceledException(), options: config))
                .Should().ThrowAsync<OperationCanceledException>();
            catalog = new VersionCatalog(local);
            var queue = catalog.Pending().Single(p => p.Profile == a.LoadoutId.Value.Value);
            catalog.ReadyCount(queue).Should().Be(0);
            queue.Account.Should().Be(991);
            var json = UpdateDocument.FindByKey(db.Db, queue.Key).Single().Payload;
            json.Should().NotContain("personal-fixture-only").And.NotContain("https://");
            await catalog.PinAsync(choice.File, true);
            await FluentActions.Awaiting(() => catalog.ResumePlanAsync(queue, default)).Should().ThrowAsync<InvalidOperationException>();
            await catalog.PinAsync((await catalog.ReadAsync(a.LoadoutId, default)).Single(c => c.File.Id == item.Id).File, false);
            var plan = await catalog.ResumePlanAsync(queue, default);
            var opens = 0;
            browser.Open = uri =>
            {
                opens++;
                uri.Host.Should().Be("www.nexusmods.com");
                uri.Query.Should().Contain("nmm=1").And.Contain($"file_id={latest}");
                var expires = DateTimeOffset.UtcNow.AddMinutes(2).ToUnixTimeSeconds();
                var handler = ActivatorUtilities.CreateInstance<NxmIpcProtocolHandler>(local);
                handler.Handle($"nxm://cyberpunk2077/mods/{page}/files/{latest}?user_id=991&key=browser-only&expires={expires}",
                    default).GetAwaiter().GetResult();
            };
            config = config with { Resume = queue.Id };
            // Simulate closing the window after transfer, before the installer starts.
            await FluentActions.Awaiting(() => catalog.UpdateBatchAsync(plan, true, false, default,
                    (remote, _, _, ct) => catalog.FetchAsync(remote, ct, new Progress<(long, long)>(), _ => { }),
                    () => throw new OperationCanceledException(), config).WaitAsync(TimeSpan.FromSeconds(12)))
                .Should().ThrowAsync<OperationCanceledException>();
            catalog = new VersionCatalog(local);
            catalog.ReadyCount(queue).Should().Be(1);
            LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, item.Id).Should().HaveCount(2);
            // Retry via the ordinary Update button for Premium, via the queue for Free.
            var resumed = premium
                ? new[] { (await catalog.ReadAsync(a.LoadoutId, default)).Single(c => c.File.Id == item.Id) }
                : await catalog.ResumePlanAsync(queue, default);
            if (premium) config = config with { Resume = null };
            var result = await catalog.UpdateBatchAsync(resumed, true, false, default, options: config);
            catalog.Pending().Should().NotContain(p => p.Id == queue.Id);
            result.Profiles.Should().Be(2);
            result.Installations.Should().Be(2);
            result.Removed.Should().Be(1);
            opens.Should().Be(premium ? 0 : 1);
            site.PageRequests.Should().Be(1);
            site.FileLists.Should().Be(1);
            site.LinkRequests.Should().Be(1);
            site.Downloads.Should().Be(1);
            File.Exists(old).Should().BeTrue();
            LibraryItem.Load(db.Db, item.Id).IsValid().Should().Be(premium);
            LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, result.First.Id).Should().HaveCount(2);

            // A broken page image must not hide the downloaded mod's own screenshot.
            var artwork = new ModArtwork(services, Path.Combine(dir.FullName, "Covers"), contentClient);
            var pictures = await artwork.GalleryAsync(result.First, default);
            pictures.Select(image => image.Kind).Should().Equal(PictureKind.Nexus, PictureKind.Archive);
            (await artwork.OpenAsync(result.First.Info, pictures[0], default)).Should().BeNull();
            (await artwork.OpenAsync(result.First.Info, pictures[1], default)).Should().NotBeNull();
            site.Downloads.Should().Be(1);

            // A withdrawn file must no longer be offered, even if it remains cached for rollback.
            site.Withdraw = true;
            using var tx = db.BeginTransaction();
            var samePage = await api.RefreshPersonalPage(db.Db, tx, mod.Uid, mod.GameDomain, default);
            samePage.Should().Be(mod.Id);
            await tx.Commit();
            var withdrawn = NexusModsFileMetadata.Load(db.Db, choice.Download!.Value.Id);
            withdrawn.Unavailable.Value.Should().BeTrue();
            var previous = NexusModsFileMetadata.Load(db.Db, choice.File.MetadataId!.Value);
            RunUpdateCheck.GetNewerFilesForExistingFile(previous).Should().BeEmpty();
            var receipt = catalog.History().Single(h => h.Changes.Any(c => c.From == item.Key));
            catalog.CanUndo(receipt).Should().Be(premium);
            if (premium)
            {
                await catalog.UndoAsync(receipt.Id, default);
                LibraryLinkedLoadoutItem.FindByLibraryItem(db.Db, item.Id).Should().HaveCount(2);
            }
            await login.Logout();
        }
        finally { dir.Delete(recursive: true); }
    }
}
