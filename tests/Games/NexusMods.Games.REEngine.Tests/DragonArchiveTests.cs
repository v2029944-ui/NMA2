using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Logging;
using NexusMods.Games.DragonsDogma2;
using NexusMods.Sdk.Localization;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class DragonArchiveTests : IDisposable
{
    private const string Lua = "reframework/autorun/Compass.lua";
    private const string Marker = "SyntheticPrivate217";
    private const string Inert = "-- inert sample";

    // One ASCII comment, no timestamps. Recreate with 7-Zip 23.01 and either relative name:
    // 7z a -t7z -m0=LZMA2 -mx=1 -mmt=1 -mtm=off -mta=off -mtc=off sample.7z <name>
    private const string Direct =
        "N3q8ryccAARaABY/EwAAAAAAAAB6AAAAAAAAAIiXz/8BAA4tLSBpbmVydCBzYW1wbGUAAQQGAAEJEwAHCwEAASEhAQAMDwAI" +
        "CgFVslSTAAAFARkMAAAAAAAAAAAAAAAAEUEAcgBlAGYAcgBhAG0AZQB3AG8AcgBrAC8AYQB1AHQAbwByAHUAbgAvAEMAbwBt" +
        "AHAAYQBzAHMALgBsAHUAYQAAABUGAQAgAAAAAAA=";
    private const string Wrapped =
        "N3q8ryccAAQX0/QcEwAAAAAAAACGAAAAAAAAADTV8G0BAA4tLSBpbmVydCBzYW1wbGUAAQQGAAEJEwAHCwEAASEhAQAMDwAI" +
        "CgFVslSTAAAFARkMAAAAAAAAAAAAAAAAEUsAZABlAG0AbwAvAHIAZQBmAHIAYQBtAGUAdwBvAHIAawAvAGEAdQB0AG8AcgB1" +
        "AG4ALwBDAG8AbQBwAGEAcwBzAC4AbAB1AGEAAAAZABUGAQAgAAAAAAA=";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("re-synthetic-");
    private readonly ArchiveCheckDiagnostics _diagnostics = new();

    public void Dispose() => _root.Delete(recursive: true);

    private DragonsDogma2Preview NewPreview() => new(DragonsDogma2Game.ReadOnlyPreview,
        () => throw new InvalidOperationException("Archive inspection must not discover installed games"), _diagnostics);

    private string Zip(string name, params (string Path, string Body)[] items)
    {
        var path = Path.Combine(_root.FullName, name);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8);
        foreach (var (entry, content) in items)
        {
            using var output = archive.CreateEntry(entry, CompressionLevel.NoCompression).Open();
            output.Write(Encoding.UTF8.GetBytes(content));
        }

        return path;
    }

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DirectAndWrappedPackagesHaveTheSameRelativeTargetAndNoExtraction(bool useSevenZip, bool wrapper)
    {
        var name = wrapper ? "demo/" + Lua : Lua;
        string path;
        if (useSevenZip)
        {
            path = Path.Combine(_root.FullName, "Проверка.7z");
            await File.WriteAllBytesAsync(path, Convert.FromBase64String(wrapper ? Wrapped : Direct));
        }
        else
        {
            path = Zip("Проверка.zip", (name, Inert));
        }

        var before = await File.ReadAllBytesAsync(path);
        var preview = NewPreview();
        Assert.Null(preview.State.Result);
        var first = await preview.Archives.ReadAsync(path, 0, CancellationToken.None);
        Assert.True(first.Complete);
        Assert.Equal(1, first.DeclaredCount);
        Assert.Equal(before.LongLength, first.SourceBytes);
        Assert.Equal(Digest(before), first.Sha256);
        var row = Assert.Single(first.Lines);
        Assert.Equal(0, row.Ordinal);
        Assert.Equal(name, row.Name);
        Assert.Equal(Lua, row.Destination);
        Assert.Equal(ArchiveSection.Destinations, row.Section);
        Assert.Equal(Digest(Encoding.ASCII.GetBytes(Inert)), row.Sha256);
        Assert.Equal(UiText.PkgLua, first.PrimaryMessage);
        Assert.Equal(RePackageIssueCode.LuaExecution, first.ReasonCode);
        Assert.Null(preview.State.Result);
        var second = await NewPreview().Archives.ReadAsync(path, 0, CancellationToken.None);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(row, Assert.Single(second.Lines));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(_root.FullName)));
    }

    [Fact]
    public async Task LocalDescriptionIsForTheCardOnlyAndEveryReportEntryUsesPublicFacts()
    {
        var description = $"name=Карта\nversion=1.0\nAuthor={Marker}\ndescription=local {Marker}\n" +
                          $"screenshot=art.png\nhomepage=https://example.invalid/mod?token={Marker}";
        var path = Zip(Marker + ".zip", ("demo/modinfo.ini", description),
            ("demo/art.png", Marker), ("demo/" + Lua, "-- " + Marker));
        var read = await NewPreview().Archives.ReadAsync(path, 0, CancellationToken.None);
        Assert.True(read.Complete);
        Assert.Equal("Карта", read.Name);
        Assert.Equal(Marker, read.Author);
        Assert.Equal("1.0", read.Version);
        Assert.Equal("local " + Marker, read.Description);
        Assert.Equal("example.invalid", read.Homepage?.Host);
        Assert.NotNull(read.Cover);
        Assert.Equal(Encoding.ASCII.GetBytes(Marker), (await read.Cover.ReadAsync(CancellationToken.None)).ToArray());
        Assert.Equal(3, read.DeclaredCount);
        var report = SupportBundle.Capture(new Version(1, 0), [], [], new IOException(Marker), null, null, _diagnostics);
        Assert.True(report.HasArchiveCheck);
        var selected = new SupportSections { ArchiveCheck = true };
        var summary = report.Summary(selected);
        Assert.Contains("ArchiveCheck " + read.ReasonCode + " operation ", summary);
        Assert.Contains($" entries 3 bytes {new FileInfo(path).Length}", summary);
        Assert.DoesNotContain(Marker, summary);
        Assert.DoesNotContain(Marker, report.Preview(selected));
        Assert.DoesNotContain("ArchiveCheck", report.Summary(selected with { ArchiveCheck = false }));
        using var output = new MemoryStream();
        report.Write(output, selected);
        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        Assert.NotEmpty(archive.Entries);
        var contents = new List<string>();
        foreach (var entry in archive.Entries)
        {
            Assert.DoesNotContain(Marker, entry.FullName);
            using var reader = new StreamReader(entry.Open());
            var text = await reader.ReadToEndAsync();
            Assert.DoesNotContain(Marker, text);
            contents.Add(text);
        }

        Assert.Contains(summary, contents);
        Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(_root.FullName)));
    }

    [Fact]
    public async Task ConflictingMembersIdentifyBothOriginsEvenWhenNamesAndContentsAreIdentical()
    {
        var path = Zip("both.zip", (Lua, Inert), (Lua, Inert));
        var read = await NewPreview().Archives.ReadAsync(path, 0, CancellationToken.None);
        Assert.Equal(RePackageIssueCode.Duplicate, read.ReasonCode);
        Assert.Equal(2, read.Lines.Length);
        foreach (var row in read.Lines)
        {
            Assert.Equal(ArchiveSection.Review, row.Section);
            Assert.Equal(Lua, row.Name);
            Assert.Equal(row.Name, row.RelatedName);
            Assert.Equal(1 - row.Ordinal, row.RelatedOrdinal);
            Assert.Contains(UiText.PkgDuplicate, row.Explanation);
        }
    }

    [Fact]
    public async Task ACompleteReadCanReportBlockedCodeAndDoesNotReuseFactsAtTheSameFileName()
    {
        var path = Zip("replacement.zip", (Lua, Inert), ("dinput8.dll", "inert"));
        var session = NewPreview();
        var result = await session.Archives.ReadAsync(path, 0, CancellationToken.None);
        Assert.True(result.Complete);
        Assert.Equal(RePackageIssueCode.NativeBlocked, result.ReasonCode);
        Assert.Equal(UiText.PkgNative, result.PrimaryMessage);
        var blocked = Assert.Single(result.Lines, row => row.Name == "dinput8.dll");
        Assert.Null(blocked.Destination);
        Assert.Equal(ArchiveSection.Review, blocked.Section);
        var clean = Zip("clean.zip", (Lua, Inert));
        File.Move(clean, path, overwrite: true);
        var changed = await session.Archives.ReadAsync(path, 0, CancellationToken.None);
        Assert.True(changed.Complete);
        Assert.NotEqual(result.Id, changed.Id);
        Assert.NotEqual(result.Sha256, changed.Sha256);
        Assert.Equal(RePackageIssueCode.LuaExecution, changed.ReasonCode);
        Assert.Equal(Lua, Assert.Single(changed.Lines).Destination);
        File.Delete(path);
        var missing = await session.Archives.ReadAsync(path, 0, CancellationToken.None);
        Assert.False(missing.Complete);
        Assert.Equal("RE_ARCHIVE_MISSING", missing.ReasonCode);
        Assert.Empty(missing.Lines);
        Assert.Null(missing.Cover);
        Assert.Null(missing.Homepage);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root.FullName));
    }
}
