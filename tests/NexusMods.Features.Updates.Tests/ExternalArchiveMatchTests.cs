using System.Security.Cryptography;
using static NexusMods.Features.Updates.ExternalProfilePreview;

namespace NexusMods.Features.Updates.Tests;

public sealed class ExternalArchiveMatchTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("nma2-mo2-");
    private const string Source = "[General]\nrepository=Nexus\ngameName=SkyrimSE\nmodID=3\nfileID=12\n";

    private string Write(string path, string content)
    {
        var file = new FileInfo(Path.Combine(_root.FullName, path));
        file.Directory!.Create();
        File.WriteAllText(file.FullName, content);
        return file.FullName;
    }

    private void Profile(string name = "Mod.zip")
    {
        Write("profiles/A/modlist.txt", "-Mod\n");
        Write("mods/Mod/meta.ini", $"[General]\ngameName=skyrimse\nmodid=3\ninstallationFile={name}\n" +
            "[installedFiles]\nsize=1\n1\\modid=3\n1\\fileid=12\n");
    }

    private string AddArchive(string name, string metadata = Source)
    {
        Write("downloads/" + name + ".meta", metadata);
        return Write("downloads/" + name, "archive");
    }

    private string[] Snapshot() => _root.EnumerateFiles("*", SearchOption.AllDirectories)
        .Select(file => file.FullName + "|" + file.LastWriteTimeUtc.Ticks + "|" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullName))))
        .Order(StringComparer.Ordinal).ToArray();

    private Row Read() => Assert.Single(Inspect(_root.FullName, vortex: false, CancellationToken.None));

    [Fact]
    public void RenamedArchiveRequiresMatchingOriginAndDuplicatesRemainAmbiguous()
    {
        Profile();
        AddArchive("Another.zip", Source.Replace("Nexus", "Other", StringComparison.Ordinal));
        AddArchive("Partial.zip", Source + "paused=true\n");
        AddArchive("Removed.zip", Source + "removed=true\n");
        AddArchive("Wrong.zip", Source.Replace("12", "19", StringComparison.Ordinal));
        AddArchive("WrongGame.zip", Source.Replace("SkyrimSE", "Fallout4", StringComparison.Ordinal));
        AddArchive("Unsupported.exe");
        Assert.Equal(Evidence.Missing, Read().Status);

        AddArchive("Renamed.7z", Source + "removed=false\npaused=false\n");
        var before = Snapshot();
        var match = Read();
        Assert.False(match.Enabled);
        Assert.Equal(Evidence.Identifiers, match.Status);
        Assert.NotNull(match.Candidate);
        Assert.Equal("Renamed.7z", match.Candidate.Name);
        Assert.Equal(match, Read());
        Assert.Equal(before, Snapshot());

        AddArchive("Mod.zip");
        before = Snapshot();
        var several = Read();
        Assert.Equal(Evidence.Ambiguous, several.Status);
        Assert.Null(several.Candidate);
        Assert.Contains("Mod.zip", several.Detail);
        Assert.Contains("Renamed.7z", several.Detail);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void IncompleteHiddenAndForeignDownloadsAreNeverConfirmedByName()
    {
        Profile();
        foreach (var field in new[] { "paused=true", "removed=true", "paused=1", "removed=invalid" })
        {
            AddArchive("Mod.zip", Source + field + "\n");
            var before = Snapshot();
            var row = Read();
            Assert.Equal(Evidence.Incomplete, row.Status);
            Assert.Null(row.Candidate);
            Assert.Equal(before, Snapshot());
        }
        AddArchive("Mod.zip", Source.Replace("Nexus", "Other", StringComparison.Ordinal));
        Assert.Equal(Evidence.Decide, Read().Status);
        Assert.Null(Read().Candidate);
    }

    [Fact]
    public async Task ExplicitReferenceComparisonUsesSizeAndBytesWithoutTouchingEitherFile()
    {
        Profile();
        var mod = AddArchive("Mod.zip");
        var same = Write("library/reference.zip", "archive");
        var other = Write("library/other.zip", "changed");
        var shortFile = Write("library/short.zip", "short");
        var before = Snapshot();
        var row = Read();
        Assert.True(await CompareAsync(_root.FullName, row, same, CancellationToken.None));
        Assert.False(await CompareAsync(_root.FullName, row, other, CancellationToken.None));
        Assert.False(await CompareAsync(_root.FullName, row, shortFile, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => CompareAsync(_root.FullName, row, mod, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => CompareAsync(_root.FullName, row, "relative.zip", CancellationToken.None));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CompareAsync(_root.FullName, row, same, new CancellationToken(true)));
        Assert.Equal(before, Snapshot());
        Assert.Equal(row, Read());
    }

    [Fact]
    public async Task StaleArchiveAndChangedMetadataRequireANewPreview()
    {
        Profile();
        AddArchive("Mod.zip");
        var reference = Write("library/reference.zip", "archive");
        var row = Read();
        Write("downloads/Mod.zip", "a longer file");
        await Assert.ThrowsAsync<IOException>(() => CompareAsync(_root.FullName, row, reference, CancellationToken.None));
        row = Read();
        Write("downloads/Mod.zip.meta", Source + "paused=true\n");
        var before = Snapshot();
        await Assert.ThrowsAsync<IOException>(() => CompareAsync(_root.FullName, row, reference, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => CompareAsync(_root.FullName, Read(), reference, CancellationToken.None));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void VortexRejectsMalformedMergeInformationAndAliasedDestinations()
    {
        foreach (var files in new[]
                 {
                     """{"source":"A","relPath":"file.ini","merged":true}""",
                     """{"source":"A","relPath":"file.ini","merged":[1]}""",
                     """{"source":"A","relPath":"file.ini","merged":["../other"]}""",
                     """{"source":"A","relPath":"dir\\file.ini"},{"source":"B","target":"DIR","relPath":"FILE.ini"}""",
                 })
        {
            var path = Write("vortex.deployment.json", "{\"version\":1,\"files\":[" + files + "]}");
            var before = Snapshot();
            Assert.Throws<InvalidDataException>(() => Inspect(path, vortex: true, CancellationToken.None));
            Assert.Equal(before, Snapshot());
        }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
