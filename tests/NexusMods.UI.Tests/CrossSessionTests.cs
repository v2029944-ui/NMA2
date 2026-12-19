using Microsoft.Extensions.DependencyInjection;
using NexusMods.Features.Updates;
using NexusMods.Paths;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CrossSessionTests
{
    [Fact]
    public async Task ClosingASecondSessionCannotRemoveAnotherDownloadsDirectory()
    {
        using var left = new NmaFixture();
        using var right = new NmaFixture();
        await using var first = left.Open();
        var manager = first.GetRequiredService<TemporaryFileManager>();
        await using var active = manager.CreateFile();
        await File.WriteAllTextAsync(active.Path.ToString(), "still downloading");
        await using (var other = right.Open())
        {
            await using var second = other.GetRequiredService<TemporaryFileManager>().CreateFile();
            await File.WriteAllTextAsync(second.Path.ToString(), "second download");
        }

        Assert.True(File.Exists(active.Path.ToString()));
        Assert.Equal("still downloading", await File.ReadAllTextAsync(active.Path.ToString()));
        await using var next = manager.CreateFile();
        await File.WriteAllTextAsync(next.Path.ToString(), "after close");
        Assert.Equal("after close", await File.ReadAllTextAsync(next.Path.ToString()));
    }

    [Fact]
    public async Task WithdrawnFileIsNotAReplacementOrReasonToRemoveAnArchiveAfterUndo()
    {
        using var lab = new NmaFixture();
        await using var services = lab.Open();
        // Exercise the same fake browser and Nexus responses as a real update and undo.
        await new NexusUpdateFlowTests(services).PersonalKeyThroughRestToAllProfilesAndCleanup(true, 92710u);
        using var catalog = new VersionCatalog(services);
        var rows = await catalog.ReadAsync(null, default);
        var original = Assert.Single(rows, r => r.File.Uses.Count == 2 && r.File.Info.Version == "1.1.3");
        Assert.Contains(rows, row => row.File.Info.Version == "1.1.4");
        Assert.False(original.HasUpdate);
        Assert.Null(original.Next);
        Assert.Null(original.Download);
        Assert.False(original.CanClean);
        Assert.Empty(VersionCatalog.InstalledTargets(rows));
    }

    [Fact]
    public async Task CancelledRequestsDoNotAcceptLateFilesEvenBeforeContinuationsRun()
    {
        var queue = new NexusMods.Networking.NexusWebApi.NexusDownloadQueue();
        var request = new NexusMods.Networking.NexusWebApi.NexusDownloadQueue.Request("test", default, default, null);
        using var cancellation = new CancellationTokenSource();
        var result = queue.WaitAsync(request, () => { }, cancellation.Token);
        cancellation.Cancel();
        Assert.False(queue.SelectArchive(request, "too late.zip"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result);
        var second = queue.WaitAsync(request, () => { }, default);
        Assert.True(queue.SelectArchive(request, "chosen.zip"));
        Assert.False(queue.SelectArchive(request, "another.zip"));
        Assert.Equal("chosen.zip", (await second).Archive);
    }
}
