using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Backend.FileExtractor;
using NexusMods.Backend.FileExtractor.Extractors;
using NexusMods.Features.Updates;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ArchiveReaderParityTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("nma2-parity-");

    private string MakeZip(params string[] names)
    {
        var path = Path.Combine(_root.FullName, Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var name in names)
        {
            var entry = archive.CreateEntry(name);
            if (name.EndsWith('/')) continue;
            using var output = entry.Open();
            output.Write("data"u8);
        }
        return path;
    }

    [Fact]
    public async Task EmptyRootMarkerIsNotAFileAndLeavesRealEntriesVisible()
    {
        await using var services = Startup.AddTestServices(new ServiceCollection().AddLogging(),
            $"NMA2-RootMarker-{Guid.NewGuid():N}", inMemory: true, GameStore.ManuallyAdded).BuildServiceProvider();
        var path = MakeZip("./", "Content/Текст.txt");
        var review = await ArchiveReview.ScanAsync([path], CancellationToken.None);
        Assert.True(review.CanImport);
        var readers = services.GetServices<IExtractor>().ToArray();
        Assert.Equal(2, readers.Length);
        foreach (var reader in readers)
        {
            var destination = _root.CreateSubdirectory(reader.GetType().Name);
            await reader.ExtractAllAsync(new NativeFileStreamFactory(FileSystem.Shared.FromUnsanitizedFullPath(path)),
                FileSystem.Shared.FromUnsanitizedFullPath(destination.FullName));
            var extracted = Assert.Single(destination.EnumerateFiles("*", SearchOption.AllDirectories));
            Assert.Equal("Текст.txt", extracted.Name);
            Assert.Equal("data", File.ReadAllText(extracted.FullName));
        }
    }

    [Fact]
    public async Task EachReaderRejectsUnsafeAndAmbiguousNamesWithoutWriting()
    {
        await using var services = Startup.AddTestServices(new ServiceCollection().AddLogging(),
            $"NMA2-DirectReaders-{Guid.NewGuid():N}", inMemory: true, GameStore.ManuallyAdded).BuildServiceProvider();
        var readers = services.GetServices<IExtractor>().ToArray();
        Assert.Equal(2, readers.Length);
        foreach (var names in new[]
                 {
                     new[] { "safe", @"sub\..\outside" }, new[] { "safe", @"D:\file" },
                     new[] { "safe", @"\\server\share\file" }, new[] { "safe", "CON.bin" },
                     new[] { "café", "CAFE\u0301" },
                 })
        {
            var path = MakeZip(names);
            var bytes = File.ReadAllBytes(path);
            foreach (var reader in readers)
            {
                var destination = _root.CreateSubdirectory(Guid.NewGuid().ToString("N"));
                await Assert.ThrowsAsync<FileExtractionException>(() =>
                    reader.ExtractAllAsync(new NativeFileStreamFactory(FileSystem.Shared.FromUnsanitizedFullPath(path)),
                        FileSystem.Shared.FromUnsanitizedFullPath(destination.FullName)));
                Assert.Empty(destination.EnumerateFileSystemInfos());
                Assert.Equal(bytes, File.ReadAllBytes(path));
            }
        }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
