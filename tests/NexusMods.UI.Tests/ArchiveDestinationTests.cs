using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Backend.FileExtractor;
using NexusMods.Backend.FileExtractor.Extractors;
using NexusMods.Features.Updates;
using NexusMods.Paths;
using NexusMods.Sdk.FileExtractor;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ArchiveDestinationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("nma2-dest-");

    private static ServiceProvider Open() =>
        Startup.AddTestServices(new ServiceCollection().AddLogging(),
            $"NMA2-Extraction-{Guid.NewGuid():N}", inMemory: true, GameStore.ManuallyAdded).BuildServiceProvider();

    private static AbsolutePath Native(string path) => FileSystem.Shared.FromUnsanitizedFullPath(path);

    private string Fixture(params string[] names)
    {
        var path = Path.Combine(_root.FullName, Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var name in names)
        {
            var entry = archive.CreateEntry(name);
            if (name.EndsWith('/')) continue;
            using var stream = entry.Open();
            stream.Write("sample"u8);
        }
        return path;
    }

    [Fact]
    public async Task ReviewedPathsAreRejectedBeforeTheFirstWriteAndCannotFallBack()
    {
        await using var services = Open();
        var extractor = services.GetRequiredService<IFileExtractor>();
        var target = _root.CreateSubdirectory("empty");
        foreach (var raw in new[] { "../outside", "data/../outside", "bad:stream", "Data/NUL.txt", "COM¹.ini",
                     "nested//empty", "unsafe\u202ename.txt", "q/./../../a", "Lpt0", "/absolute.txt" })
        {
            var path = Fixture("first.txt", raw);
            var bytes = File.ReadAllBytes(path);
            var review = await ArchiveReview.ScanAsync([path], CancellationToken.None);
            Assert.False(review.CanImport);
            await Assert.ThrowsAsync<FileExtractionException>(() => extractor.ExtractAllAsync(Native(path), Native(target.FullName)));
            Assert.Empty(target.EnumerateFileSystemInfos());
            Assert.False(File.Exists(Path.Combine(_root.FullName, "outside")));
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
    }

    [Fact]
    public async Task RejectsAmbiguousTreesInEitherOrderBeforeExtraction()
    {
        await using var services = Open();
        var extractor = services.GetRequiredService<IFileExtractor>();
        var target = _root.CreateSubdirectory("target");
        foreach (var entries in new[]
                 {
                     new[] { "data", "DATA/" }, new[] { "data/", "DATA" }, new[] { "a/b", "a" },
                     new[] { "a", "a/b" }, new[] { "cafe\u0301", "CAFÉ" }, new[] { "x.txt", "X.txt " },
                 })
        {
            var path = Fixture(entries);
            await Assert.ThrowsAsync<FileExtractionException>(() => extractor.ExtractAllAsync(Native(path), Native(target.FullName)));
            Assert.Empty(target.EnumerateFileSystemInfos());
        }
    }

    [Fact]
    public async Task ExternalReaderChecksItsOwnListingBeforeRunningExtraction()
    {
        await using var services = Open();
        var reader = Assert.Single(services.GetServices<IExtractor>().OfType<SevenZipExtractor>());
        var target = _root.CreateSubdirectory("target");
        var path = Fixture("first.txt", "data/invalid", "DATA");
        await Assert.ThrowsAsync<FileExtractionException>(() =>
            reader.ExtractAllAsync(new NativeFileStreamFactory(Native(path)), Native(target.FullName), CancellationToken.None));
        Assert.Empty(target.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task ExistingDestinationIsPreservedAndValidUnicodeExtractsWithBothReaders()
    {
        await using var services = Open();
        var path = Fixture("Data/", "Data/Снег/音.txt");
        var seen = 0;
        foreach (var reader in services.GetServices<IExtractor>())
        {
            var target = _root.CreateSubdirectory("reader-" + ++seen);
            await reader.ExtractAllAsync(new NativeFileStreamFactory(Native(path)), Native(target.FullName), CancellationToken.None);
            var text = Path.Combine(target.FullName, "Data", "Снег", "音.txt");
            Assert.Equal("sample", File.ReadAllText(text));
        }
        Assert.Equal(2, seen);
        var protectedDir = _root.CreateSubdirectory("protected");
        var original = Path.Combine(protectedDir.FullName, "file.txt");
        File.WriteAllText(original, "original");
        var replacing = Fixture("first.txt", "file.txt");
        await Assert.ThrowsAsync<FileExtractionException>(() => services.GetRequiredService<IFileExtractor>()
            .ExtractAllAsync(Native(replacing), Native(protectedDir.FullName)));
        Assert.False(File.Exists(Path.Combine(protectedDir.FullName, "first.txt")));
        Assert.Equal("original", File.ReadAllText(original));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
