using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NexusMods.Archives.Nx.Packing;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Paths.Extensions.Nx.Extensions;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Settings;
using Xunit.Abstractions;

namespace NexusMods.DataModel.SchemaVersions.Tests;

public sealed class PortableSnapshotTests(ITestOutputHelper helper) : ALegacyDatabaseTest(helper), IDisposable
{
    private const string Contents = "verified portable file";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("nma2-relocation-");
    private string Source => Path.Combine(_root.FullName, "source");
    private string Snapshot => Path.Combine(_root.FullName, "backup");
    private string Portable => Path.Combine(_root.FullName, "portable");
    private string Restored => Path.Combine(_root.FullName, "restored");
    private string Selected => Path.Combine(_root.FullName, "selected");
    private string Renamed => Path.Combine(Selected, "новое имя.nx");

    private IHost OpenHost(string store) => new HostBuilder()
        .ConfigureServices(services => AddServices(services).OverrideSettingsForTests<DataModelSettings>(
            settings => settings with
            {
                UseInMemoryDataModel = false,
                MnemonicDBPath = new ConfigurablePath(null, Path.Combine(store, "MnemonicDB.rocksdb")),
                ArchiveLocations = [new ConfigurablePath(null, Path.Combine(store, "Archives"))],
            }))
        .Build();

    private async Task<byte[]> PrepareAsync(bool digest = true)
    {
        ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "Resources", "Databases", "Migration-8.rocksdb.zip"), Source);
        Directory.CreateDirectory(Path.Combine(Source, "Archives"));
        Directory.CreateDirectory(Selected);
        var input = Directory.CreateDirectory(Path.Combine(_root.FullName, "input"));
        File.WriteAllBytes(Path.Combine(input.FullName, "file.bin"), Encoding.UTF8.GetBytes(Contents));
        new NxPackerBuilder()
            .AddFolder(FileSystem.Shared.FromUnsanitizedFullPath(input.FullName))
            .WithMaxNumThreads(1)
            .WithOutput(FileSystem.Shared.FromUnsanitizedFullPath(Renamed))
            .Build();
        var bytes = File.ReadAllBytes(Renamed);
        var archive = new
        {
            FileName = Path.Combine(_root.FullName, "offline", "old.nx"),
            Length = bytes.LongLength,
            Modified = File.GetLastWriteTimeUtc(Renamed).Ticks,
            Sha256 = digest ? Convert.ToHexString(SHA256.HashData(bytes)) : null,
        };
        var links = new[] { new { Archive = archive, Files = new[] { Contents.xxHash3AsUtf8().Value } } };
        using (var host = OpenHost(Source))
        {
            var connection = host.Services.GetRequiredService<IConnection>();
            await host.Services.GetRequiredService<MigrationService>().MigrateAll();
            using var tx = connection.BeginTransaction();
            _ = new UpdateDocument.New(tx) { Key = "nma/archives/1", Payload = JsonSerializer.Serialize(links) };
            await tx.Commit();
        }
        Assert.Contains("1 external archives excluded", LibraryBackup.Run("backup", Source, Snapshot));
        Assert.DoesNotContain(_root.Name, File.ReadAllText(Path.Combine(Snapshot, "snapshot.json")));
        return bytes;
    }

    private async Task CheckRestoredAsync(byte[] expected)
    {
        var path = Assert.Single(Directory.GetFiles(Path.Combine(Restored, "Archives")));
        Assert.Equal(expected, File.ReadAllBytes(path));
        using var host = OpenHost(Restored);
        var store = host.Services.GetRequiredService<IFileStore>();
        store.ReloadCaches();
        var hash = Contents.xxHash3AsUtf8();
        Assert.True(await store.HaveFile(hash));
        Assert.Equal(Encoding.UTF8.GetBytes(Contents), await store.Load(hash));
    }

    [Fact]
    public async Task RestoredStoreReadsRenamedArchiveAfterBothSourcesGoOffline()
    {
        var bytes = await PrepareAsync();
        var before = File.ReadAllBytes(Path.Combine(Snapshot, "snapshot.json"));
        File.WriteAllBytes(Path.Combine(Selected, "unrelated.nx"), new byte[bytes.Length]);
        Assert.Contains("Matched 1 external", LibraryBackup.Run("match", Snapshot, archiveFolder: Selected));
        Assert.False(Directory.Exists(Portable));
        LibraryBackup.Run("pack", Snapshot, Portable, Selected);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(Snapshot, "snapshot.json")));
        Assert.Equal(bytes, File.ReadAllBytes(Renamed));
        Directory.Move(Selected, Selected + "-offline");
        Directory.Move(Snapshot, Snapshot + "-offline");
        Directory.Move(Source, Source + "-offline");
        Assert.Contains("0 external archives excluded", LibraryBackup.Run("verify", Portable));
        LibraryBackup.Run("restore", Portable, Restored);
        await CheckRestoredAsync(bytes);
    }

    [Fact]
    public async Task SameNameAndSizeCannotSubstituteForDigest()
    {
        var bytes = await PrepareAsync();
        bytes[^1] ^= 1;
        File.Move(Renamed, Path.Combine(_root.FullName, "other.nx"));
        File.WriteAllBytes(Path.Combine(Selected, "old.nx"), bytes);
        var error = Assert.Throws<InvalidDataException>(() => LibraryBackup.Run("match", Snapshot, archiveFolder: Selected));
        Assert.Contains("old.nx", error.Message);
        Assert.Contains("no match", error.Message);
        Assert.Throws<InvalidDataException>(() => LibraryBackup.Run("pack", Snapshot, Portable, Selected));
        Assert.Throws<InvalidDataException>(() => LibraryBackup.Run("restore-with-archives", Snapshot, Restored, Selected));
        Assert.False(Directory.Exists(Portable));
        Assert.False(Directory.Exists(Restored));
        Assert.Empty(Directory.GetDirectories(_root.FullName, "*.incomplete"));
    }

    [Fact]
    public async Task OldLinksWithoutDigestMustRemainExternal()
    {
        var bytes = await PrepareAsync(digest: false);
        var error = Assert.Throws<InvalidDataException>(() => LibraryBackup.Run("pack", Snapshot, Portable, Selected));
        Assert.Contains("no SHA-256", error.Message);
        Assert.False(Directory.Exists(Portable));
        Assert.Equal(bytes, File.ReadAllBytes(Renamed));
        Assert.Contains("1 external archives excluded", LibraryBackup.Run("verify", Snapshot));
    }

    [Fact]
    public async Task RestoreCanResolveLinksWithoutPublishingAnotherSnapshot()
    {
        var bytes = await PrepareAsync();
        Assert.Throws<IOException>(() => LibraryBackup.Run("restore-with-archives", Snapshot, Path.Combine(Selected, "child"), Selected));
        LibraryBackup.Run("restore-with-archives", Snapshot, Restored, Selected);
        Assert.False(Directory.Exists(Portable));
        Assert.Equal(bytes, File.ReadAllBytes(Renamed));
        Directory.Move(Selected, Selected + "-offline");
        await CheckRestoredAsync(bytes);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
