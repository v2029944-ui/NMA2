using System.Security.Cryptography;

namespace NexusMods.Features.Updates.Tests;

public sealed class ReleaseStagingTests : IDisposable
{
    private static readonly ReleaseBundle Bundle = new(new Version(1, 2, 3), "NMA2-1.2.3-win-x64-selfcontained.zip", 3, "test", true);
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("nma2-stage-");
    private string Destination => Path.Combine(_root.FullName, "NMA2-1.2.3");

    private ReleaseStaging Prepare()
    {
        var stage = ReleaseStaging.Create(Bundle, _root.FullName);
        File.WriteAllBytes(stage.Partial, "abc"u8.ToArray());
        return stage;
    }

    private static Task<string> PublishAsync(ReleaseStaging stage, CancellationToken token = default) =>
        stage.PublishAsync("manifest"u8.ToArray(), "proof"u8.ToArray(), SHA256.HashData("abc"u8), token);

    [Fact]
    public void RejectsNetworkAndDevicePrefixesWithoutAccessingTheNetwork()
    {
        foreach (var path in new[] { @"\\host\share", "//host/share", @"/\host\share", @"\/host\share", @"\\?\C:\local", @"\\.\C:\local", @"C:relative", @":\invalid" })
            Assert.False(LocalDownloadPath.HasDriveRoot(path));
        Assert.True(LocalDownloadPath.HasDriveRoot("D:/local"));
        Assert.True(LocalDownloadPath.HasDriveRoot(@"C:\local"));
        Assert.False(LocalDownloadPath.IsDirectory("relative"));
        Assert.False(LocalDownloadPath.IsLocal("//host/share"));
        Assert.False(LocalDownloadPath.IsDirectory(Path.Combine(_root.FullName, "missing")));
        Assert.Throws<IOException>(() => ReleaseStaging.Create(Bundle, "relative"));
        Assert.Throws<InvalidDataException>(() => ReleaseStaging.Create(Bundle with { Name = "../escape" }, _root.FullName));
        Assert.Empty(_root.GetFileSystemInfos());
    }

    [Fact]
    public async Task PublishesOnlyTheVerifiedBytesAndBothDocuments()
    {
        var stage = Prepare();
        Assert.False(Directory.Exists(Destination));
        Assert.Equal(Destination, await PublishAsync(stage));
        Assert.False(Directory.Exists(Path.GetDirectoryName(stage.Partial)));
        Assert.Equal(3, Directory.GetFileSystemEntries(Destination).Length);
        Assert.Equal("abc"u8.ToArray(), File.ReadAllBytes(Path.Combine(Destination, Bundle.Name)));
        Assert.Equal("manifest"u8.ToArray(), File.ReadAllBytes(Path.Combine(Destination, "SHA256SUMS")));
        Assert.Equal("proof"u8.ToArray(), File.ReadAllBytes(Path.Combine(Destination, "SHA256SUMS.minisig")));
    }

    [Fact]
    public async Task RechecksSameLengthReplacementAfterTransfer()
    {
        var stage = Prepare();
        using (var input = File.OpenRead(stage.Partial))
            await ReleaseBundle.CheckBytesAsync(input, SHA256.HashData("abc"u8), CancellationToken.None);
        File.WriteAllBytes(stage.Partial, "abd"u8.ToArray());
        await Assert.ThrowsAsync<CryptographicException>(() => PublishAsync(stage));
        Assert.False(Directory.Exists(Destination));
    }

    [Fact]
    public async Task RejectsAdditionalEntriesAndPreservesThem()
    {
        var stage = Prepare();
        var extra = Path.Combine(Path.GetDirectoryName(stage.Partial)!, "SHA256SUMS");
        File.WriteAllText(extra, "external");
        await Assert.ThrowsAsync<IOException>(() => PublishAsync(stage));
        Assert.False(Directory.Exists(Destination));
        Assert.Equal("external", File.ReadAllText(extra));
        Assert.Equal("abc"u8.ToArray(), File.ReadAllBytes(stage.Partial));
    }

    [Fact]
    public async Task RejectsMissingPayloadOrDirectoryInItsPlace()
    {
        var stage = Prepare();
        File.Delete(stage.Partial);
        await Assert.ThrowsAsync<IOException>(() => PublishAsync(stage));
        Directory.CreateDirectory(stage.Partial);
        await Assert.ThrowsAsync<IOException>(() => PublishAsync(stage));
        Assert.True(Directory.Exists(stage.Partial));
        Assert.False(Directory.Exists(Destination));
    }

    [Fact]
    public async Task DoesNotReplaceDestinationCreatedDuringDownload()
    {
        var stage = Prepare();
        Directory.CreateDirectory(Destination);
        var other = Path.Combine(Destination, Bundle.Name);
        File.WriteAllText(other, "external");
        await Assert.ThrowsAsync<IOException>(() => PublishAsync(stage));
        Assert.Equal("external", File.ReadAllText(other));
        Assert.Single(Directory.GetFileSystemEntries(Destination));
        Assert.Equal("abc"u8.ToArray(), File.ReadAllBytes(stage.Partial));
    }

    [Fact]
    public async Task CancellationLeavesOnlyIncompleteData()
    {
        var stage = Prepare();
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PublishAsync(stage, stop.Token));
        Assert.False(Directory.Exists(Destination));
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(stage.Partial)!));
        Assert.Equal("abc"u8.ToArray(), File.ReadAllBytes(stage.Partial));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
