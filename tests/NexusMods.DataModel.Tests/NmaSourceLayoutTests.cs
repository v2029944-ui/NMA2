using NexusMods.DataModel.Import;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Library;

namespace NexusMods.DataModel.Tests;

public class NmaSourceLayoutTests
{
    [Fact]
    public async Task ResolvesOnlyOrdinaryDistinctLocationsAndNeverCreatesMissingDatabaseFiles()
    {
        var memory = new InMemoryFileSystem();
        IFileSystem fs = memory;
        var home = fs.FromUnsanitizedFullPath(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "nma-layout")));
        var root = home.Combine("Original");
        var db = root.Combine("DataModel/MnemonicDB.rocksdb");
        var archives = db.Parent.Combine("Archives");
        var own = home.Combine("NMA2/MnemonicDB.rocksdb");
        var target = new DataModelSettings { MnemonicDBPath = new ConfigurablePath(null, own.GetFullPath()) };
        db.CreateDirectory();
        archives.CreateDirectory();
        var visited = new HashSet<AbsolutePath>();
        var layout = new NmaSourceLayout(fs, folder => visited.Add(folder));
        var request = new NmaSource(root.GetFullPath(), []);
        var resolved = layout.Resolve(request, target);
        Assert.Equal(db.GetFullPath(), resolved.Folder);
        Assert.Equal(archives.GetFullPath(), Assert.Single(resolved.Archives));
        Assert.Contains(archives, visited);
        Assert.Contains(db, visited);
        var missing = Assert.Throws<NmaImportException>(() => NmaSourceLayout.OpenGuard(db));
        Assert.Equal(NmaFailure.InvalidSource, missing.Reason);
        Assert.False(db.Combine("LOCK").FileExists);

        await db.Combine("LOCK").WriteAllTextAsync("");
        await db.Combine("IDENTITY").WriteAllTextAsync("c257988c-c6a3-43c7-a594-f35094e966a4");
        await db.Combine("CURRENT").WriteAllTextAsync("MANIFEST-\n");
        await db.Combine("MANIFEST-").WriteAllTextAsync("unused");
        using var guard = NmaSourceLayout.OpenGuard(db);
        Assert.False(guard.CanWrite);
        Assert.Throws<NmaImportException>(() => NmaSourceLayout.ReadIdentity(db));
        await db.Combine("CURRENT").WriteAllTextAsync("MANIFEST-123\n");
        Assert.Throws<NmaImportException>(() => NmaSourceLayout.ReadIdentity(db));
        await db.Combine("MANIFEST-123").WriteAllTextAsync("ok");
        Assert.Equal("c257988c-c6a3-43c7-a594-f35094e966a4", NmaSourceLayout.ReadIdentity(db));
        var overlap = Assert.Throws<NmaImportException>(() =>
            layout.Resolve(request with { Archives = [home.GetFullPath()] }, target));
        Assert.Equal(NmaFailure.SameLocation, overlap.Reason);
        Assert.False(own.DirectoryExists());
    }
}
