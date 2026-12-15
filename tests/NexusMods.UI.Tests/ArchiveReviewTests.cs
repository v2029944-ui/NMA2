using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using NexusMods.App.UI.Workbench;

namespace NexusMods.UI.Tests;

public sealed class ArchiveReviewTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("nma2-review-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class QueueProgress : IProgress<int>
    {
        public List<int> Steps { get; } = [];
        public void Report(int value) => Steps.Add(value);
    }

    private string Archive(string name, string file, string text)
    {
        var path = Path.Combine(_root, name + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry(file).Open(), new UTF8Encoding(false));
        writer.Write(text);
        return path;
    }

    [Fact]
    public async Task NativeEngineValidatesAgainAndHoldsReadLocksDuringImport()
    {
        string[] files = [Archive("Мод с пробелом", "Текстуры/Ёж.txt", "v1"), Archive("分", "текстуры/ёж.txt", "v2")];
        var result = await ArchiveReview.ScanAsync(files, CancellationToken.None);
        result.CanImport.Should().BeTrue();
        result.Totals.Conflicts.Should().Be(1);
        result.Findings.Single().Sources.Should().Equal(0, 1);
        using (await ArchiveReview.LockVerifiedAsync(files, result, CancellationToken.None))
        {
            if (OperatingSystem.IsWindows())
            {
                Action write = () => File.AppendAllText(files[0], "changed");
                write.Should().Throw<IOException>();
            }
        }
        File.AppendAllText(files[0], "changed");
        var recheck = () => ArchiveReview.LockVerifiedAsync(files, result, CancellationToken.None);
        await recheck.Should().ThrowAsync<InvalidDataException>();
    }

    [Fact]
    public async Task ExportOmitsLocalPathsAndShowsMissingDependencies()
    {
        string[] files = [Archive("Проверка", "Мод/manifest.json", """
            {"Name":"Мод","UniqueID":"a","Version":"1.0","Dependencies":[{"UniqueID":"b","MinimumVersion":"1.4"}]}
            """)];
        var result = await ArchiveReview.ScanAsync(files, CancellationToken.None);
        result.Totals.Dependencies.Should().Be(1);
        result.Packages[0].Mods.Single().Name.Should().Be("Мод");
        using var output = new MemoryStream();
        await result.ExportAsync(files, output, CancellationToken.None);
        using var doc = JsonDocument.Parse(output.ToArray());
        doc.RootElement.GetProperty("archives")[0].GetProperty("name").GetString().Should().Be("Проверка.zip");
        doc.RootElement.ToString().Should().NotContain(Path.GetFileName(_root));
    }

    [Fact]
    public async Task ComparesZipAgainstSevenZipAndVerifiesBoth()
    {
        var seven = Path.Combine(_root, "Ночные огни.7Z");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Resources", "data_7zip_lzma2.7z"), seven);
        string[] files = [seven, Archive("Новый", "ROOTFILE.txt", "replacement")];
        var progress = new QueueProgress();
        var report = await ArchiveReview.ScanAsync(files, CancellationToken.None, progress);
        progress.Steps.Should().Equal(0, 1, 2);
        report.CanImport.Should().BeTrue();
        report.Packages[0].Files.Should().Be(3);
        report.Totals.Conflicts.Should().Be(1);
        report.Findings.Single().Sources.Should().Equal(0, 1);
        using var locks = await ArchiveReview.LockVerifiedAsync(files, report, CancellationToken.None);
        Directory.EnumerateFileSystemEntries(_root).Should().HaveCount(2);
    }

    [Fact]
    public async Task BlocksUnsafeArchiveBeforeImport()
    {
        string[] files = [Archive("unsafe", "../escape", "test")];
        var report = await ArchiveReview.ScanAsync(files, CancellationToken.None);
        report.CanImport.Should().BeFalse();
        report.Totals.Errors.Should().BeGreaterThan(0);
        var start = () => ArchiveReview.LockVerifiedAsync(files, report, CancellationToken.None);
        await start.Should().ThrowAsync<InvalidDataException>();
    }

    [Fact]
    public async Task CancelledRequestReleasesHandles()
    {
        string[] files = [Archive("Пример", "a.txt", "hello")];
        var action = () => ArchiveReview.ScanAsync(files, new CancellationToken(true));
        await action.Should().ThrowAsync<OperationCanceledException>();
        File.Delete(files[0]);
    }
}
