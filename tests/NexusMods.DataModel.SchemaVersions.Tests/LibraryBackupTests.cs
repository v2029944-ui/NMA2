using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NexusMods.Sdk.Library;

namespace NexusMods.DataModel.SchemaVersions.Tests;

public sealed class LibraryBackupTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("nma2-library-");
    private string Store => Path.Combine(_root.FullName, "DataModel");
    private string Snapshot => Path.Combine(_root.FullName, "snapshot");
    private string Restored => Path.Combine(_root.FullName, "restored");
    private string Manifest => Path.Combine(Snapshot, "snapshot.json");

    public LibraryBackupTests()
    {
        ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "Resources", "Databases", "Migration-8.rocksdb.zip"), Store);
        Directory.CreateDirectory(Path.Combine(Store, "Archives"));
        File.WriteAllBytes(Path.Combine(Store, "Archives", "тест.nx"), "archive bytes"u8.ToArray());
        File.WriteAllText(Path.Combine(_root.FullName, "excluded.txt"), "excluded");
    }

    private static string[] Inventory(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))
            .Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void OfflineRestoreCanBeOpenedAndCopiedAgainWithoutTheSource()
    {
        var original = Inventory(Store);
        Assert.NotEmpty(original);
        LibraryBackup.Run("backup", Store, Snapshot);
        Assert.Equal(original, Inventory(Store));
        Directory.Move(Store, Store + "-offline");
        LibraryBackup.Run("verify", Snapshot);
        using var document = JsonDocument.Parse(File.ReadAllBytes(Manifest));
        var manifest = document.RootElement;
        Assert.Equal(7, manifest.GetProperty("Schema").GetInt32());
        Assert.True(manifest.GetProperty("Complete").GetBoolean());
        Assert.Equal(original.Length, manifest.GetProperty("Files").GetArrayLength());
        Assert.Contains("external-links", manifest.GetProperty("Exclusions").EnumerateArray().Select(item => item.GetString()));
        Assert.DoesNotContain(_root.Name, File.ReadAllText(Manifest));
        Assert.False(File.Exists(Path.Combine(Snapshot, "excluded.txt")));
        LibraryBackup.Run("restore", Snapshot, Restored);
        Assert.Equal(original, Inventory(Restored));
        LibraryBackup.Run("backup", Restored, Snapshot + "-second");
        Assert.Equal(original, Inventory(Path.Combine(Snapshot + "-second", "DataModel")));
        Assert.Equal(original, Inventory(Store + "-offline"));
    }

    [Theory]
    [InlineData("archive")]
    [InlineData("missing")]
    [InlineData("manifest")]
    [InlineData("extra")]
    [InlineData("database")]
    public void CorruptionCannotPublishARestore(string damage)
    {
        var before = Inventory(Store);
        LibraryBackup.Run("backup", Store, Snapshot);
        var archive = Path.Combine(Snapshot, "DataModel", "Archives", "тест.nx");
        switch (damage)
        {
            case "archive": File.WriteAllText(archive, "archive bytez"); break;
            case "missing": File.Delete(archive); break;
            case "manifest": File.AppendAllText(Manifest, " "); break;
            case "extra": File.Copy(archive, archive + ".nx"); break;
            case "database": File.AppendAllText(Path.Combine(Snapshot, "DataModel", "MnemonicDB.rocksdb", "CURRENT"), "x"); break;
        }
        Assert.Throws<InvalidDataException>(() => LibraryBackup.Run("restore", Snapshot, Restored));
        Assert.False(Directory.Exists(Restored));
        Assert.Equal(before, Inventory(Store));
    }

    [Fact]
    public void ExistingAndOverlappingTargetsAreNeverReused()
    {
        var before = Inventory(Store);
        Assert.Throws<IOException>(() => LibraryBackup.Run("backup", Store, Path.Combine(Store, "nested")));
        LibraryBackup.Run("backup", Store, Snapshot);
        var saved = Inventory(Snapshot);
        Assert.Throws<IOException>(() => LibraryBackup.Run("backup", Store, Snapshot));
        Assert.Throws<IOException>(() => LibraryBackup.Run("restore", Snapshot, Store));
        Assert.Equal(before, Inventory(Store));
        Assert.Equal(saved, Inventory(Snapshot));
    }

    [Fact]
    public void BusyDatabaseAndUnfinishedArchivesAreRefused()
    {
        using (File.Open(Path.Combine(Store, "MnemonicDB.rocksdb", "LOCK"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var error = Assert.Throws<NmaImportException>(() => LibraryBackup.Run("backup", Store, Snapshot));
            Assert.Equal(NmaFailure.InUse, error.Reason);
            Assert.False(Directory.Exists(Snapshot));
        }
        File.WriteAllText(Path.Combine(Store, "Archives", "unfinished.tmp"), "partial");
        Assert.Throws<IOException>(() => LibraryBackup.Run("backup", Store, Snapshot));
        Assert.False(Directory.Exists(Snapshot));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
