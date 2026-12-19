using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Sdk.Library;

namespace NexusMods.DataModel.SchemaVersions.Tests;

// These RocksDB archives ship in upstream 48284f3. Unlike a migration test, the
// importer must inspect their original schema without upgrading a single file.
public sealed class OriginalPreviewTests(IServiceProvider services)
{
    [Theory]
    [InlineData("Issue-2608.rocksdb.zip")]
    [InlineData("Migration-5.rocksdb.zip")]
    [InlineData("Migration-6.rocksdb.zip")]
    [InlineData("Migration-7.rocksdb.zip")]
    [InlineData("SDV.2_5_2025.rocksdb.zip")]
    public async Task LegacyLibrariesRemainVisibleButProfilesWithoutPriorityDataCannotBeSelected(string archive)
    {
        using var fixture = new OriginalDatabase(archive);
        var importer = services.GetRequiredService<INmaImportService>();
        var preview = await importer.PreviewAsync(fixture.Source, null, default);
        Assert.NotEmpty(preview.Mods);
        Assert.NotEmpty(preview.Profiles);
        foreach (var profile in preview.Profiles)
        {
            Assert.Equal(NmaStatus.Incompatible, profile.Status);
            Assert.False(profile.Selectable);
            var error = Assert.Throws<NmaImportException>(() => preview.Review(new NmaSelection([], [profile.Id])));
            Assert.Equal(NmaFailure.InvalidSelection, error.Reason);
        }

        var reopened = await importer.PreviewAsync(fixture.Source, null, default);
        Assert.NotEmpty(preview.Snapshot);
        Assert.Equal(preview.Snapshot, reopened.Snapshot);
        fixture.AssertUnchanged();
    }

    [Fact]
    public async Task MissingCoreLibraryAttributesStillFailClosed()
    {
        using var fixture = new OriginalDatabase("SDV.4_11_2024.rocksdb.zip");
        var importer = services.GetRequiredService<INmaImportService>();
        var error = await Assert.ThrowsAsync<NmaImportException>(() => importer.PreviewAsync(fixture.Source, null, default));
        Assert.Equal(NmaFailure.Incompatible, error.Reason);
        fixture.AssertUnchanged();
    }

    private sealed class OriginalDatabase : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("original-nma-");
        private readonly string[] _before;
        public NmaSource Source => new(_root.FullName, []);

        public OriginalDatabase(string archive)
        {
            ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "Resources", "Databases", archive), _root.FullName);
            _root.CreateSubdirectory("Archives");
            _before = Contents();
        }

        private string[] Contents() => _root.EnumerateFiles("*", SearchOption.AllDirectories)
            .OrderBy(file => file.FullName, StringComparer.Ordinal)
            .Select(file => file.FullName + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullName))))
            .ToArray();

        public void AssertUnchanged() => Assert.Equal(_before, Contents());
        public void Dispose() => _root.Delete(recursive: true);
    }
}
