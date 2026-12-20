using System.Security.Cryptography;
using static NexusMods.Features.Updates.ExternalProfilePreview;

namespace NexusMods.Features.Updates.Tests;

public sealed class ExternalProfilePreviewTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("nma2-external-");

    private string Write(string relative, string content)
    {
        var file = new FileInfo(Path.Combine(_root.FullName, relative));
        file.Directory!.Create();
        File.WriteAllText(file.FullName, content);
        return file.FullName;
    }

    private string[] Snapshot() => _root.EnumerateFiles("*", SearchOption.AllDirectories)
        .Select(item => item.FullName + "|" + item.LastWriteTimeUtc.Ticks + "|" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(item.FullName))))
        .Order(StringComparer.Ordinal).ToArray();

    private Row[] Read() => Inspect(_root.FullName, false, CancellationToken.None);

    private void Mod(string name, int count = 1)
    {
        Write($"mods/{name}/meta.ini", $"[General]\ngameName=SkyrimSE\nmodid=3\ninstallationFile={name}.zip\n" +
            $"[installedFiles]\nsize={count}\n1\\modid=3\n1\\fileid=12\n");
        Write($"downloads/{name}.zip", "content");
        Write($"downloads/{name}.zip.meta", "[General]\ngameName=skyrimse\nmodID=3\nfileID=12");
    }

    [Fact]
    public void OrganizerPreservesProfileOrderStatesAndInputAcrossReads()
    {
        Write("profiles/B/modlist.txt", "# header\n+Снег\n");
        Write("profiles/A/modlist.txt", "\uFEFF# header\r\n-Снег\r\n+UI_separator\r\n*DLC\r\n+Lost");
        Write("profiles/A/plugins.txt", "# comment\n*Active.esp\nOther.esp\n");
        Write("profiles/A/loadorder.txt", "A.esm\n");
        Write("overwrite/output.esp", "generated");
        Mod("Снег");
        var before = Snapshot();
        var rows = Read();
        Assert.Equal(8, rows.Length);
        Assert.Equal(("A", "Снег", (bool?)false, 1, Evidence.Identifiers),
            (rows[0].Profile, rows[0].Name, rows[0].Enabled, rows[0].Position, rows[0].Status));
        Assert.Contains("Снег.zip", rows[0].Detail);
        Assert.Equal(Evidence.Separator, rows[1].Status);
        Assert.Null(rows[1].Enabled);
        Assert.Equal(Evidence.Unsupported, rows[2].Status);
        Assert.Equal(Evidence.Missing, rows[3].Status);
        Assert.Equal(("plugins.txt", "2"), (rows[4].Name, rows[4].Detail));
        Assert.Equal(("loadorder.txt", "1"), (rows[5].Name, rows[5].Detail));
        Assert.Equal(("B", (bool?)true, 1), (rows[6].Profile, rows[6].Enabled, rows[6].Position));
        Assert.Equal(Evidence.Overwrite, rows[7].Status);
        Assert.Equal(rows, Read());
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void NamesAloneNeverProveAnArchiveMatch()
    {
        Write("profiles/Test/modlist.txt", "+A\n+B\n+C\n+D\n+E\n+F");
        Mod("A", 2);
        Mod("B");
        Write("downloads/B.zip.meta", "[General]\ngameName=SkyrimSE\nmodID=3\nfileID=55");
        Mod("C");
        Write("downloads/C.zip.meta", "[General]\ngameName=AnotherGame\nmodID=3\nfileID=12");
        Mod("D");
        Write("downloads/D.zip", "");
        Write("mods/E/meta.ini", "[General]\ninstallationFile=../A.zip");
        Write("mods/F/meta.ini", "[General]\ninstallationFile=setup.exe");
        Write("downloads/setup.exe", "not an archive");
        var before = Snapshot();
        Assert.Equal(new[] { Evidence.Ambiguous, Evidence.Decide, Evidence.Decide, Evidence.Missing, Evidence.Missing,
            Evidence.Unsupported }, Read().Select(row => row.Status));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void InvalidOrAmbiguousSourcesCannotBePreviewedAsValidProfiles()
    {
        Write("profiles/A/modlist.txt", "+../outside");
        Assert.Throws<InvalidDataException>(Read);
        Write("profiles/A/modlist.txt", "+First\n-first");
        Assert.Throws<InvalidDataException>(Read);
        Write("profiles/A/modlist.txt", "+First");
        Write("mods/First/meta.ini", "[General]\nmodid=3\nmodID=4");
        Assert.Throws<InvalidDataException>(Read);
        Assert.Throws<OperationCanceledException>(() => Inspect(_root.FullName, false, new CancellationToken(true)));
        Assert.Throws<InvalidDataException>(() => Inspect("relative", false, CancellationToken.None));
    }

    [Fact]
    public void VortexCountsDeployedAndMergedFilesWithoutOpeningTheStagingPaths()
    {
        var file = Write("vortex.deployment.json", """
            {"version":1,"gameId":"skyrimse","deploymentMethod":"hardlink_activator",
             "stagingPath":"outside","files":[{"source":"Snow","relPath":"textures\\snow.dds"},
               {"source":"Snow","relPath":"effects.esp"},{"source":"Snow","relPath":"merged.ini","merged":["frost"]}]}
            """);
        var before = Snapshot();
        var rows = Inspect(file, true, CancellationToken.None);
        Assert.Equal(2, rows.Length);
        Assert.Contains(new Row("skyrimse", "Snow", null, 0, Evidence.Deployed, "hardlink_activator · 2"), rows);
        Assert.Contains(new Row("skyrimse", "Snow", null, 0, Evidence.Merged, "hardlink_activator · 1"), rows);
        Assert.Equal(rows, Inspect(file, true, CancellationToken.None));
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void VortexRejectsUnknownSchemaUnsafeEntriesAndDuplicateDestinations()
    {
        foreach (var json in new[]
                 {
                     """{"version":2,"files":[]}""",
                     """{"version":1,"files":[{"source":"Mod","relPath":"../escape"}]}""",
                     """{"version":1,"files":[{"source":"A","relPath":"abc"},{"source":"B","relPath":"ABC"}]}""",
                     """{"version":1,"files":[{"source":"A","relPath":"abc","target":"C:\\escape"}]}""",
                 })
        {
            var file = Write("vortex.deployment.json", json);
            var before = Snapshot();
            Assert.Throws<InvalidDataException>(() => Inspect(file, true, CancellationToken.None));
            Assert.Equal(before, Snapshot());
        }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
