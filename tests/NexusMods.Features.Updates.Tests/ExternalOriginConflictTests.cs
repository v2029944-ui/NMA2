using static NexusMods.Features.Updates.ExternalProfilePreview;

namespace NexusMods.Features.Updates.Tests;

public sealed class ExternalOriginConflictTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("nma2-origin-");

    [Fact]
    public void GeneralFileIdMustAgreeWithTheInstalledFileBeforeAnyMatch()
    {
        var profile = _root.CreateSubdirectory("profiles/Play");
        var mod = _root.CreateSubdirectory("mods/Mod");
        var downloads = _root.CreateSubdirectory("downloads");
        File.WriteAllText(Path.Combine(profile.FullName, "modlist.txt"), "+Mod\n");
        const string source = "[General]\ngameName=SkyrimSE\nmodid=3\n";
        var archive = Path.Combine(downloads.FullName, "Mod.zip");
        File.WriteAllText(archive, "sample");
        File.WriteAllText(archive + ".meta", source + "fileid=12\n");
        var meta = Path.Combine(mod.FullName, "meta.ini");
        const string installed = "[installedFiles]\nsize=1\n1\\modid=3\n1\\fileid=12\n";
        foreach (var name in new[] { "Mod.zip", "Old.zip" })
        {
            var header = source + $"installationFile={name}\n";
            var conflict = header + "fileID=99\n" + installed;
            File.WriteAllText(meta, conflict);
            var rejected = Assert.Single(Inspect(_root.FullName, vortex: false, CancellationToken.None));
            Assert.NotEqual(Evidence.Identifiers, rejected.Status);
            Assert.Null(rejected.Candidate);
            Assert.Equal(conflict, File.ReadAllText(meta));
            File.WriteAllText(meta, header + "fileID=12\n" + installed);
            var valid = Assert.Single(Inspect(_root.FullName, vortex: false, CancellationToken.None));
            Assert.Equal(Evidence.Identifiers, valid.Status);
            Assert.Equal("Mod.zip", Assert.IsType<Archive>(valid.Candidate).Name);
        }
        Assert.Equal("sample", File.ReadAllText(archive));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
