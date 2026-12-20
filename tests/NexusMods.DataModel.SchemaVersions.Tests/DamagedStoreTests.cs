using System.IO.Compression;
using System.Security.Cryptography;
using RocksDbSharp;
using Xunit;

namespace NexusMods.DataModel.SchemaVersions.Tests;

public sealed class DamagedStoreTests
{
    [Fact]
    public void UnreadableManifestRefusesBackupAndReleasesTheSource()
    {
        var root = Directory.CreateTempSubdirectory("nma2-corrupt-store-");
        try
        {
            var source = Path.Combine(root.FullName, "DataModel");
            var database = Path.Combine(source, "MnemonicDB.rocksdb");
            var destination = Path.Combine(root.FullName, "snapshot");
            ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "Resources", "Databases", "Migration-8.rocksdb.zip"), source);
            Directory.CreateDirectory(Path.Combine(source, "Archives"));
            var manifest = Assert.Single(Directory.EnumerateFiles(database, "MANIFEST-*"));
            File.WriteAllBytes(manifest, [1, 2, 3]);
            string[] Inventory() => Directory.EnumerateFiles(root.FullName, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(file => file + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))))
                .ToArray();
            var before = Inventory();

            var error = Assert.Throws<InvalidDataException>(() => LibraryBackup.Run("backup", source, destination));
            Assert.IsType<RocksDbException>(error.InnerException);
            Assert.False(string.IsNullOrWhiteSpace(error.Message));
            Assert.DoesNotContain(root.Name, error.Message);
            Assert.False(Directory.Exists(destination));
            Assert.Equal(before, Inventory());
            using var exclusive = File.Open(Path.Combine(database, "LOCK"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Assert.True(exclusive.CanWrite);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
