using System.Security.Cryptography;

namespace NexusMods.Features.Updates.Tests;

public sealed class BrowserArchiveTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("nma2-browser-");
    private const string Name = "TweakXL-4197-1-11-4-1751245300";
    private string Candidate => Path.Combine(_root.FullName, Name + " (2).zip");

    private Task<BrowserArchive?> FindAsync(CancellationToken token = default) =>
        BrowserArchive.FindAsync(_root.FullName, 4197, "TweakXL", "1.11.4", 3, token);

    [Fact]
    public async Task SuggestsOnlyOneCompleteMatchingVariantAndChecksItsContentsAgain()
    {
        File.WriteAllBytes(Candidate, "abc"u8.ToArray());
        File.WriteAllBytes(Path.Combine(_root.FullName, Name + ".zip.crdownload"), "abc"u8.ToArray());
        var match = Assert.IsType<BrowserArchive>(await FindAsync());
        Assert.Equal(Candidate, match.FullPath);
        var hash = Convert.ToHexString(SHA256.HashData("abc"u8));
        Assert.Equal(hash, match.Fingerprint);
        BrowserArchive.RequireMatch(Candidate, match.Fingerprint, hash);
        File.WriteAllBytes(Candidate, "abd"u8.ToArray());
        var changed = Assert.IsType<BrowserArchive>(await FindAsync());
        Assert.NotEqual(match.Fingerprint, changed.Fingerprint);
        Assert.Throws<InvalidDataException>(() => BrowserArchive.RequireMatch(Candidate, match.Fingerprint, changed.Fingerprint));
        Assert.Equal("abd"u8.ToArray(), File.ReadAllBytes(Candidate));
    }

    [Fact]
    public async Task AmbiguousFilesRequireManualSelection()
    {
        File.WriteAllBytes(Candidate, "abc"u8.ToArray());
        File.WriteAllBytes(Path.Combine(_root.FullName, Name + ".7z"), "def"u8.ToArray());
        Assert.Null(await FindAsync());
        Assert.Equal(2, _root.GetFiles().Length);
    }

    [Fact]
    public async Task IncompleteUnrelatedAndNestedFilesAreNeverSuggested()
    {
        foreach (var suffix in new[] { ".zip.part", ".zip.crdownload", ".rar" })
            File.WriteAllBytes(Path.Combine(_root.FullName, Name + suffix), "abc"u8.ToArray());
        var nested = _root.CreateSubdirectory("вложенные");
        File.WriteAllBytes(Path.Combine(nested.FullName, Name + ".zip"), "abc"u8.ToArray());
        File.WriteAllBytes(Path.Combine(_root.FullName, "TweakXL-4198-1-11-4-1751245300.zip"), "abc"u8.ToArray());
        File.WriteAllBytes(Path.Combine(_root.FullName, "TweakXL-4197-1-11-3-1751245300.zip"), "abc"u8.ToArray());
        File.WriteAllBytes(Candidate, "ab"u8.ToArray());
        Assert.Null(await FindAsync());
        Assert.False(BrowserArchive.IsLocalFile(Name + ".zip"));
        Assert.Null(await BrowserArchive.FindAsync(_root.FullName, 4197, "TweakXL", "1.11.4", 0, CancellationToken.None));
    }

    [Fact]
    public async Task MovedFileCannotBeAcceptedFromAnEarlierSuggestion()
    {
        File.WriteAllBytes(Candidate, "abc"u8.ToArray());
        var match = Assert.IsType<BrowserArchive>(await FindAsync());
        var moved = Path.Combine(_root.FullName, "moved.zip");
        File.Move(Candidate, moved);
        Assert.Throws<InvalidDataException>(() => BrowserArchive.RequireMatch(Candidate, match.Fingerprint, match.Fingerprint));
        Assert.Equal("abc"u8.ToArray(), File.ReadAllBytes(moved));
    }

    [Fact]
    public async Task CancellationStopsBeforeInspectingAnyFolder()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FindAsync(stop.Token));
        Assert.Empty(_root.GetFileSystemInfos());
    }

    public void Dispose() => _root.Delete(recursive: true);
}
