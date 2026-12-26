using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Collections;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Threading;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewPatchOwnerTests
{
    private const string Relative = "archive/pc/mod/lights.archive";
    private static readonly byte[] Original = Encoding.UTF8.GetBytes("Lights-1.0");
    private static readonly byte[] Patched = Encoding.UTF8.GetBytes("Lights-1.0 patched");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResumingAPatchRequiresThePendingFileToBelongToTheTarget(bool changeOwner)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var observed = new ObservedStore(services);
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var game = NmaFixture.Game(services);
        var target = await manager.CreateLoadout(game, "Target");
        var other = await manager.CreateLoadout(game, "Other");
        using var input = new MemoryStream(Original);
        var original = await MultiHasher.HashStream(input);
        var file = await Descriptor(services, fixture, original.Crc32);
        var revision = await services.GetRequiredService<NexusModsLibrary>()
            .GetOrAddCollectionRevision(file, file.CollectionSlug, file.CollectionRevisionNumber, default);
        var items = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
        var download = Assert.Single(items);
        var parent = await InstallCollectionJob.Create(observed, target.LoadoutId, file, revision, items);
        var member = Assert.Single(NexusCollectionItemLoadoutGroup.All(connection.Db));
        var child = Assert.Single(member.AsLoadoutItemGroup().Children);
        var patched = LoadoutFile.Load(connection.Db, child.Id);
        Assert.Equal(Patched, await observed.Load(patched.Hash, default));
        Assert.True(observed.Backups > 0);

        // Reconstruct a pending patch. The only difference between runs is the
        // owner of the child. Its parent, original bytes and source stay equal.
        using (var tx = connection.BeginTransaction())
        {
            var retired = new GameInstallMetadata.New(tx)
            {
                Store = GameStore.ManuallyAdded,
                Path = Path.Combine(fixture.Root.FullName, "absent"),
                GameId = PreviewActionFixture.ProtectedNexusId,
                Name = "Unavailable",
            };
            tx.Add(other.Id, Loadout.Installation, retired.Id);
            tx.Add(parent.Id, NexusCollectionLoadoutGroup.SetupPending, Null.Instance);
            tx.Add(parent.Id, LoadoutItem.Disabled, Null.Instance);
            tx.Retract(member.Id, NexusCollectionItemLoadoutGroup.Download, download.Id);
            tx.Retract(member.Id, NexusCollectionItemLoadoutGroup.IsRequired, true);
            tx.Add(member.Id, NexusCollectionItemLoadoutGroup.PendingDownload, download);
            tx.Add(member.Id, LoadoutItem.Disabled, Null.Instance);
            tx.Add(child.Id, LoadoutFile.Hash, original.XxHash3);
            tx.Add(child.Id, LoadoutFile.Size, original.Size);
            if (changeOwner) tx.Add(child.Id, LoadoutItem.Loadout, other.Id);
            await tx.Commit();
        }

        var before = connection.Db;
        var registry = services.GetRequiredService<IGameRegistry>();
        Assert.True(registry.TryGetGameInstallation(Loadout.Load(before, target.Id), out _));
        Assert.False(registry.TryGetGameInstallation(Loadout.Load(before, other.Id), out _));
        Assert.Equal(target.LoadoutId, LoadoutItem.Load(before, member.Id).LoadoutId);
        Assert.Equal(changeOwner ? other.LoadoutId : target.LoadoutId, LoadoutItem.Load(before, child.Id).LoadoutId);
        Assert.Equal(child.Id, Assert.Single(LoadoutItemGroup.Load(before, member.Id).Children).Id);
        Assert.Equal(member.Id, Assert.Single(NexusCollectionItemLoadoutGroup.PendingDownload.Find(before, download)));
        Assert.Equal(Original, await observed.Load(LoadoutFile.Load(before, child.Id).Hash, default));
        var backups = observed.Backups;
        var error = await Record.ExceptionAsync(async () =>
        {
            await InstallCollectionJob.Create(observed, target.LoadoutId, file, revision, items);
        });
        var after = connection.Db;
        var result = LoadoutFile.Load(after, child.Id);
        var bytes = await observed.Load(result.Hash, default);
        Assert.Equal(Original, await observed.Load(original.XxHash3, default));
        Assert.Equal(Patched, await observed.Load(patched.Hash, default));
        Assert.Equal(member.Id, LoadoutItem.Load(after, child.Id).ParentId.Value);
        Assert.Equal(parent.Id, LoadoutItem.Load(after, member.Id).ParentId.Value);
        if (!changeOwner)
        {
            Assert.Null(error);
            Assert.True(observed.Backups > backups);
            Assert.True(CollectionDownloader.IsFullyInstalled(items, NexusCollectionLoadoutGroup.Load(after, parent.Id).AsCollectionGroup(), after));
            Assert.Equal(Patched, bytes);
            Assert.Equal(target.LoadoutId, LoadoutItem.Load(after, child.Id).LoadoutId);
            return;
        }

        Assert.Multiple(
            () => Assert.Equal(UiText.GameChangesUnavailable, Assert.IsType<InvalidOperationException>(error).Message),
            () => Assert.Equal(backups, observed.Backups),
            () => Assert.Equal(before.BasisTxId, after.BasisTxId),
            () => Assert.True(NexusCollectionLoadoutGroup.Load(after, parent.Id).IsSetupPending),
            () => Assert.True(LoadoutItem.Load(after, parent.Id).IsDisabled),
            () => Assert.True(LoadoutItem.Load(after, member.Id).IsDisabled),
            () => Assert.Equal(member.Id, Assert.Single(NexusCollectionItemLoadoutGroup.PendingDownload.Find(after, download))),
            () => Assert.Empty(after.Datoms(NexusCollectionItemLoadoutGroup.Download, download.Id)),
            () => Assert.Equal(other.LoadoutId, LoadoutItem.Load(after, child.Id).LoadoutId),
            () => Assert.Equal(original.XxHash3, result.Hash),
            () => Assert.Equal(original.Size, result.Size),
            () => Assert.Equal(Original, bytes));
    }

    private static async Task<NexusModsCollectionLibraryFile.ReadOnly> Descriptor(
        IServiceProvider services, NmaFixture fixture, Crc32Value crc)
    {
        var fs = services.GetRequiredService<IFileSystem>();
        var library = services.GetRequiredService<ILibraryService>();
        var source = await library.AddLocalFile(fs.FromUnsanitizedFullPath(VersionCatalogTests.Archive(fixture.Root, "Lights", "1.0")));
        var member = new
        {
            name = "Lamp",
            domainName = "cyberpunk2077",
            version = "1.0",
            source = new { type = "browse", md5 = source.AsLibraryFile().Md5.Value, url = "https://www.nexusmods.com/cyberpunk2077" },
            patches = new Dictionary<string, Crc32Value> { [Relative] = crc },
            hashes = Array.Empty<object>(),
        };
        var path = Path.Combine(fixture.Root.FullName, "owner-patch.zip");
        using (var descriptor = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var manifest = descriptor.CreateEntry("collection.json").Open())
                JsonSerializer.Serialize(manifest, new { info = new { name = "Lamp", domainName = "cyberpunk2077" }, mods = new[] { member } });
            using var patch = new MemoryStream();
            BsDiff.BinaryPatch.Create(Original, Patched, patch);
            using var delta = descriptor.CreateEntry($"patches/Lamp/{Relative}.diff").Open();
            delta.Write(patch.ToArray());
        }

        var local = await library.AddLocalFile(fs.FromUnsanitizedFullPath(path));
        using var tx = services.GetRequiredService<IConnection>().BeginTransaction();
        tx.Add(local.Id, NexusModsCollectionLibraryFile.CollectionSlug, CollectionSlug.From("mylabx"));
        tx.Add(local.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, RevisionNumber.From(1));
        return NexusModsCollectionLibraryFile.Load((await tx.Commit()).Db, local.Id);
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
