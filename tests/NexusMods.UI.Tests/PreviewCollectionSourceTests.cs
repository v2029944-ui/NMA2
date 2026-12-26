using System.IO.Compression;
using System.Text;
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
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Threading;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewCollectionSourceTests
{
    private const string Relative = "archive/pc/mod/lights.archive";
    private static readonly byte[] Original = Encoding.UTF8.GetBytes("Lights-1.0");
    private static readonly byte[] Patched = Encoding.UTF8.GetBytes("Lights-1.0 patched");

    [Theory]
    [InlineData("ordinary", false)]
    [InlineData("ordinary", true)]
    [InlineData("replicated", false)]
    [InlineData("replicated", true)]
    [InlineData("bundled", false)]
    [InlineData("bundled", true)]
    public async Task RecheckTheSelectedSourceBeforeStagingAnyGroupOrPatch(string route, bool protect)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var connection = services.GetRequiredService<IConnection>();
        var observed = new ObservedStore(services);
        var game = NmaFixture.Game(services);
        var target = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Target");
        var bundled = route == "bundled";
        var (descriptor, revision) = bundled
            ? await CollectionRepeatTests.Import(services, fixture, omitLast: false)
            : await External(services, fixture, route == "replicated");
        var items = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        Assert.NotEmpty(items);
        var selected = descriptor.Id;
        if (!bundled)
        {
            var status = CollectionDownloader.GetStatus(Assert.Single(items), connection.Db);
            Assert.True(status.IsInLibrary(out var source));
            selected = source.Id;
            Assert.NotEqual(descriptor.Id, selected);
        }

        // The revision, selected downloads and their MD5 values are unchanged.
        // Only the current owner of the archive that supplies the files varies.
        var owner = protect ? PreviewActionFixture.ProtectedGame : game.Game.GameId;
        using (var tx = connection.BeginTransaction())
        {
            tx.Add(selected, LocalFile.TargetGame, owner);
            await tx.Commit();
        }

        var before = connection.Db;
        Assert.True(LocalFile.TargetGame.TryGetValue(LocalFile.Load(before, selected), out var actual));
        Assert.Equal(owner, actual);
        Assert.False(CollectionDownloader.GetCollectionGroup(revision, target.LoadoutId, before).HasValue);
        Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(before, selected));
        var entry = LibraryArchive.Load(before, selected).Children.First().AsLibraryFile();
        var contents = await observed.Load(entry.Hash, default);
        var error = await Record.ExceptionAsync(async () =>
        {
            await InstallCollectionJob.Create(observed, target.LoadoutId, descriptor, revision, items);
        });
        var after = connection.Db;
        var group = CollectionDownloader.GetCollectionGroup(revision, target.LoadoutId, after);
        Assert.Equal(contents, await observed.Load(entry.Hash, default));
        if (protect)
        {
            Assert.Multiple(
                () => Assert.Equal(UiText.GameChangesUnavailable, Assert.IsType<InvalidOperationException>(error).Message),
                () => Assert.Equal(before.BasisTxId, after.BasisTxId),
                () => Assert.Equal(0, observed.Backups),
                () => Assert.False(group.HasValue),
                () => Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(after, selected)));
            return;
        }

        Assert.Null(error);
        Assert.True(group.HasValue);
        Assert.True(CollectionDownloader.IsFullyInstalled(items, group.Value.AsCollectionGroup(), after));
        if (bundled) return;
        Assert.True(observed.Backups > 0);
        var link = Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(after, selected));
        Assert.Equal(target.LoadoutId, link.AsLoadoutItem().LoadoutId);
        var child = Assert.Single(link.AsLoadoutItemGroup().Children);
        Assert.Equal(Patched, await observed.Load(LoadoutFile.Load(after, child.Id).Hash, default));
    }

    private static async Task<(NexusModsCollectionLibraryFile.ReadOnly, CollectionRevisionMetadata.ReadOnly)> External(
        IServiceProvider services, NmaFixture fixture, bool replicate)
    {
        var fs = services.GetRequiredService<IFileSystem>();
        var library = services.GetRequiredService<ILibraryService>();
        var source = await library.AddLocalFile(fs.FromUnsanitizedFullPath(VersionCatalogTests.Archive(fixture.Root, "Lights", "1.0")));
        using var input = new MemoryStream(Original);
        using var output = new MemoryStream(Patched);
        var before = await MultiHasher.HashStream(input);
        var after = await MultiHasher.HashStream(output);
        var member = new
        {
            name = "Lamp",
            domainName = "cyberpunk2077",
            version = "1.0",
            source = new { type = "browse", md5 = source.AsLibraryFile().Md5.Value, url = "https://www.nexusmods.com/cyberpunk2077" },
            patches = new Dictionary<string, Crc32Value> { [Relative] = before.Crc32 },
            hashes = Enumerable.Repeat(new { path = Relative, md5 = after.Md5 }, replicate ? 1 : 0),
        };
        var path = Path.Combine(fixture.Root.FullName, "source-patch.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var manifest = zip.CreateEntry("collection.json").Open())
                JsonSerializer.Serialize(manifest, new { info = new { name = "Lamp", domainName = "cyberpunk2077" }, mods = new[] { member } });
            using var patch = new MemoryStream();
            BsDiff.BinaryPatch.Create(Original, Patched, patch);
            using var delta = zip.CreateEntry($"patches/Lamp/{Relative}.diff").Open();
            delta.Write(patch.ToArray());
        }

        var local = await library.AddLocalFile(fs.FromUnsanitizedFullPath(path));
        var slug = CollectionSlug.From("mylabx");
        var number = RevisionNumber.From(1);
        using var tx = services.GetRequiredService<IConnection>().BeginTransaction();
        tx.Add(local.Id, NexusModsCollectionLibraryFile.CollectionSlug, slug);
        tx.Add(local.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, number);
        var file = NexusModsCollectionLibraryFile.Load((await tx.Commit()).Db, local.Id);
        var revision = await services.GetRequiredService<NexusModsLibrary>().GetOrAddCollectionRevision(file, slug, number, default);
        return (file, revision);
    }

    private sealed class ObservedStore(IServiceProvider services) : IFileStore, IServiceProvider
    {
        private readonly IFileStore _inner = services.GetRequiredService<IFileStore>();
        private int _backups;
        internal int Backups => Volatile.Read(ref _backups);

        public object? GetService(Type type) => type == typeof(IFileStore) ? this : services.GetService(type);

        public Task BackupFiles(IEnumerable<ArchivedFileEntry> backups, bool deduplicate, CancellationToken token)
        {
            Interlocked.Increment(ref _backups);
            return _inner.BackupFiles(backups, deduplicate, token);
        }

        public IEnumerable<Hash> UnavailableExternalContent(CancellationToken token) => _inner.UnavailableExternalContent(token);
        public ValueTask<bool> HaveFile(Hash hash) => _inner.HaveFile(hash);
        public Task ExtractFiles(IEnumerable<(Hash Hash, AbsolutePath Dest)> files, CancellationToken token,
            Action<(int Current, int Max)>? progress) => _inner.ExtractFiles(files, token, progress);
        public Task<Dictionary<Hash, byte[]>> ExtractFiles(IEnumerable<Hash> files, CancellationToken token) =>
            _inner.ExtractFiles(files, token);
        public Task<Stream> GetFileStream(Hash hash, CancellationToken token) => _inner.GetFileStream(hash, token);
        public Task<byte[]> Load(Hash hash, CancellationToken token) => _inner.Load(hash, token);
        public AsyncFriendlyReaderWriterLock.WriteLockDisposable WriteLock() => _inner.WriteLock();
        public void ReloadCaches() => _inner.ReloadCaches();
    }
}
