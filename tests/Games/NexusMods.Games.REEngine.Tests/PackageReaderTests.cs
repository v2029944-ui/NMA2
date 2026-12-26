using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using NexusMods.Features.Updates;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PackageReaderTests : IDisposable
{
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("re-reader-");

    public void Dispose() => _scratch.Delete(recursive: true);

    private string WriteZip(params (string Name, byte[] Data)[] items)
    {
        var source = Path.Combine(_scratch.FullName, "Проверка.zip");
        using var output = new FileStream(source, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8);
        foreach (var (name, data) in items)
        {
            var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
            using var stream = entry.Open();
            stream.Write(data);
        }
        return source;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Fact]
    public async Task RealZipPreservesEntriesAndReadsOnlyOneChosenCoverWithoutExtraction()
    {
        Assert.True(ArchiveReview.EngineAvailable);
        var description = "name=Река\nscreenshot=cover.png\n"u8.ToArray();
        var script = "return 123"u8.ToArray();
        var cover = "illustration"u8.ToArray();
        var other = "other"u8.ToArray();
        var file = WriteZip(("demo/", []), ("demo/MODINFO.INI", description), ("demo/cover.png", cover),
            ("demo/Other.JpEg", other), ("demo/reframework/autorun/test.lua", script));
        var before = await File.ReadAllBytesAsync(file);
        var result = await RePackageReader.ReadAsync(file);
        Assert.Equal(RePackageReadStatus.Complete, result.Status);
        Assert.True(result.Tree.Complete);
        Assert.Equal(Hash(before), result.Tree.Sha256);
        Assert.Equal(before.LongLength, result.SourceBytes);
        Assert.Equal(5, result.EntryCount);
        Assert.Equal(description.LongLength + cover.Length + other.Length + script.Length, result.ExpandedBytes);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, result.Tree.Entries.Select(item => item.Ordinal));
        Assert.Equal(ReEntryKind.Directory, result.Tree.Entries[0].Kind);
        Assert.Null(result.Tree.Entries[0].Sha256);
        Assert.Equal(description, result.Tree.Entries[1].DescriptionBytes!.Value.ToArray());
        Assert.Equal(Hash(description), result.Tree.Entries[1].Sha256);
        Assert.Equal("demo/reframework/autorun/test.lua", result.Tree.Entries[4].Name);
        Assert.Equal(Hash(script), result.Tree.Entries[4].Sha256);
        Assert.Null(result.Tree.Entries[4].ReadCoverAsync);
        var chosen = result.Tree.Entries[2].ReadCoverAsync;
        var alternate = result.Tree.Entries[3].ReadCoverAsync;
        Assert.NotNull(chosen);
        Assert.NotNull(alternate);
        Assert.Equal(cover, (await chosen(CancellationToken.None)).ToArray());
        await Assert.ThrowsAsync<IOException>(() => alternate(CancellationToken.None).AsTask());
        Assert.Equal(cover, (await chosen(CancellationToken.None)).ToArray());
        Assert.Equal(before, await File.ReadAllBytesAsync(file));
        Assert.Equal(file, Assert.Single(Directory.GetFileSystemEntries(_scratch.FullName)));
    }

    [Fact]
    public async Task RealSevenZipReportsExplicitDirectoriesAndNoInventedPerFilePackedSize()
    {
        Assert.True(ArchiveReview.EngineAvailable);
        var path = Path.Combine(_scratch.FullName, "fixture.7z");
        await using (var sample = GetType().Assembly.GetManifestResourceStream("re-sample.7z"))
        {
            Assert.NotNull(sample);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await sample.CopyToAsync(output);
        }

        var original = await File.ReadAllBytesAsync(path);
        Assert.Equal("4a3e7fc9a08c337eac681a9be1d1312e6e47d6703a819409f5fc1d2513e48578", Hash(original));
        var result = await RePackageReader.ReadAsync(path);
        Assert.Equal(RePackageReadStatus.Complete, result.Status);
        Assert.Equal(Hash(original), result.Tree.Sha256);
        Assert.True(result.Tree.Complete);
        Assert.Equal(8, result.EntryCount);
        Assert.Equal(39L, result.ExpandedBytes);
        Assert.Equal(Enumerable.Range(0, 8), result.Tree.Entries.Select(entry => entry.Ordinal));
        Assert.All(result.Tree.Entries, entry => Assert.Null(entry.PackedSize));
        Assert.All(result.Tree.Entries.Take(5), entry => Assert.Equal(ReEntryKind.Directory, entry.Kind));
        var files = result.Tree.Entries.Skip(5).ToArray();
        Assert.Equal(new[] { "deepFolder/deepFolder2/deepFolder3/deepFolder4/deepFile.txt", "folder1/folder1file.txt", "rootFile.txt" },
            files.Select(entry => entry.Name));
        Assert.Equal(new long[] { 12, 15, 12 }, files.Select(entry => entry.Size));
        Assert.All(files, entry => Assert.Equal(64, entry.Sha256!.Length));
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        Assert.Equal(path, Assert.Single(Directory.GetFileSystemEntries(_scratch.FullName)));
    }

    [Fact]
    public async Task AReplacementWithIdenticalBytesAndTimestampCannotReplayTheCover()
    {
        var path = WriteZip(("cover.jpg", "picture"u8.ToArray()));
        var result = await RePackageReader.ReadAsync(path);
        Assert.Equal(RePackageReadStatus.Complete, result.Status);
        var read = Assert.Single(result.Tree.Entries).ReadCoverAsync;
        Assert.NotNull(read);
        var savedTime = File.GetLastWriteTimeUtc(path);
        var old = Path.Combine(_scratch.FullName, "old.zip");
        File.Move(path, old);
        File.Copy(old, path);
        File.SetLastWriteTimeUtc(path, savedTime);
        Assert.Equal(Hash(await File.ReadAllBytesAsync(old)), Hash(await File.ReadAllBytesAsync(path)));
        var error = await Assert.ThrowsAsync<IOException>(() => read(CancellationToken.None).AsTask());
        Assert.DoesNotContain(_scratch.FullName, error.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("picture"u8.ToArray(), (await Assert.Single((await RePackageReader.ReadAsync(path)).Tree.Entries)
            .ReadCoverAsync!(CancellationToken.None)).ToArray());
    }

    [Fact]
    public async Task WorkerRejectsAChangedContainerAndAChangedSelectedEntry()
    {
        Assert.True(ArchiveReview.EngineAvailable);
        var path = WriteZip(("cover.png", "data"u8.ToArray()));
        var digest = Hash(await File.ReadAllBytesAsync(path));
        var foreign = Hash("not the archive"u8.ToArray());
        using var held = ReLocalHandle.Open(path);
        var pinned = RePackageReader.WorkerPath(held);
        Assert.Null(await ArchivePreviewWorker.InspectAsync(pinned, "zip", foreign, CancellationToken.None));
        Assert.Null(await ArchivePreviewWorker.ReadCoverAsync(pinned, "zip", digest, 0, foreign, CancellationToken.None));
        held.Recheck();
    }

    [Fact]
    public async Task DuplicateNamesAreBothRetainedByTheirOriginalOrdinals()
    {
        var path = WriteZip(("first.lua", "a"u8.ToArray()), ("same.lua", "b"u8.ToArray()), ("same.lua", "c"u8.ToArray()));
        var result = await RePackageReader.ReadAsync(path);
        Assert.Equal(RePackageReadStatus.RepeatedName, result.Status);
        Assert.False(result.Tree.Complete);
        Assert.Equal(3, result.EntryCount);
        Assert.Equal(new[] { 1, 2 }, result.Tree.Entries.Where(item => item.Name == "same.lua").Select(item => item.Ordinal));
        Assert.All(result.Tree.Entries, item => Assert.Null(item.ReadCoverAsync));
    }

    [Fact]
    public async Task MalformedZipAndEmptyArchivesStayDistinctFromMissingPaths()
    {
        var missing = Path.Combine(_scratch.FullName, "broken.zip");
        var absent = await RePackageReader.ReadAsync(missing);
        Assert.Equal(RePackageReadStatus.Missing, absent.Status);
        Assert.Null(absent.Tree.Sha256);
        Assert.False(absent.Tree.Complete);
        Assert.Null(absent.EntryCount);
        Assert.Null(absent.ExpandedBytes);
        Assert.Null(absent.SourceBytes);
        await File.WriteAllBytesAsync(missing, "truncated"u8.ToArray());
        var broken = await RePackageReader.ReadAsync(missing);
        Assert.Equal(RePackageReadStatus.Corrupt, broken.Status);
        Assert.False(broken.Tree.Complete);
        Assert.Equal(Hash("truncated"u8.ToArray()), broken.Tree.Sha256);
        var empty = await RePackageReader.ReadAsync(WriteZip());
        Assert.Equal(RePackageReadStatus.Empty, empty.Status);
        Assert.False(empty.Tree.Complete);
        Assert.Equal(0, empty.EntryCount);
        Assert.Empty(empty.Tree.Entries);
    }

    [Fact]
    public async Task RejectedPathsAndCallerCancellationDoNotInitiateAlternativeReaders()
    {
        var relative = await RePackageReader.ReadAsync("relative.zip");
        Assert.Equal(RePackageReadStatus.UnsafePath, relative.Status);
        Assert.False(relative.Tree.Complete);
        var unsafePath = await RePackageReader.ReadAsync(Path.Combine(_scratch.FullName, "..", "x.zip"));
        Assert.Equal(RePackageReadStatus.UnsafePath, unsafePath.Status);
        var unsupported = await RePackageReader.ReadAsync(Path.Combine(_scratch.FullName, "unavailable.rar"));
        Assert.Equal(RePackageReadStatus.Unsupported, unsupported.Status);
        Assert.Empty(Directory.GetFileSystemEntries(_scratch.FullName));
        var file = WriteZip(("cover.png", "bytes"u8.ToArray()));
        using var source = new CancellationTokenSource();
        source.Cancel();
        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RePackageReader.ReadAsync(file, source.Token));
        Assert.Equal(source.Token, cancelled.CancellationToken);
        var inspected = await RePackageReader.ReadAsync(file);
        var read = Assert.Single(inspected.Tree.Entries).ReadCoverAsync;
        Assert.NotNull(read);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read(source.Token).AsTask());
        Assert.Equal("bytes"u8.ToArray(), (await read(CancellationToken.None)).ToArray());
    }
}
