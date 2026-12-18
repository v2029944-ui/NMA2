using NexusMods.App.UI.Workbench;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;

namespace NexusMods.Features.Updates.Tests;

public class TransferFilesTests
{
    [Fact]
    public async Task CleanupOnlyRemovesTheSelectedBatchAndItsResumeMarker()
    {
        IFileSystem fs = new InMemoryFileSystem();
        var root = fs.FromUnsanitizedFullPath(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var files = new TransferFiles(root);
        var first = new PendingBatch(Guid.NewGuid(), DateTimeOffset.UtcNow, null, null,
            [new PendingItem(1, "A", "1", "2", null, 42, []), new PendingItem(2, "B", "1", "2", 3, null, [])],
            false, false, false, false, []);
        var other = first with { Id = Guid.NewGuid() };

        Assert.Throws<InvalidOperationException>(() => files.Prepare(first, EntityId.From(3)));
        Assert.False(root.DirectoryExists());
        var path = files.Prepare(first, EntityId.From(42));
        Assert.Equal(root.Combine($"{first.Id:N}-42.part"), path);
        var resume = root.Combine($"{first.Id:N}-42.part.resume");
        var keep = files.Prepare(other, EntityId.From(42));
        var keepResume = root.Combine($"{other.Id:N}-42.part.resume");
        await path.WriteAllTextAsync("first");
        await resume.WriteAllTextAsync("marker");
        await keep.WriteAllTextAsync("second");
        await keepResume.WriteAllTextAsync("other marker");

        files.Remove(first);
        files.Remove(first);

        Assert.False(path.FileExists);
        Assert.False(resume.FileExists);
        Assert.Equal("second", await keep.ReadAllTextAsync());
        Assert.Equal("other marker", await keepResume.ReadAllTextAsync());
        Assert.False(Directory.Exists(root.GetFullPath()));
    }
}
