using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class StoreIdentityTests : IDisposable
{
    private readonly DirectoryInfo _sandbox = Directory.CreateTempSubdirectory("re-store-identity-");

    private string Manifest => Path.Join(_sandbox.FullName, "steamapps", "appmanifest_42.acf");

    private Task WriteManifestAsync(string folder) =>
        File.WriteAllTextAsync(Manifest, $$"""
            "AppState" { "appid" "42" "StateFlags" "4" "installdir" "{{folder}}" }
            """);

    private async Task<ReSteamCandidate> ReadCandidateAsync()
    {
        var scan = await ReSteamReader.ReadAsync(42, [_sandbox.FullName]);
        Assert.Empty(scan.Problems);
        var candidate = Assert.Single(scan.Candidates);
        Assert.Equal(ReEvidenceStatus.Observed, candidate.Status);
        Assert.NotNull(candidate.RootIdentity);
        Assert.False(string.IsNullOrWhiteSpace(candidate.RootIdentity.VolumeId));
        Assert.False(string.IsNullOrWhiteSpace(candidate.RootIdentity.FileId));
        return candidate;
    }

    [Fact]
    public async Task IdentityFollowsTheGameDirectoryAndNotItsNameManifestOrParent()
    {
        var common = _sandbox.CreateSubdirectory(Path.Join("steamapps", "common"));
        var original = common.CreateSubdirectory("Example");
        await WriteManifestAsync("Example");
        var first = await ReadCandidateAsync();
        Assert.Equal(original.FullName, first.Root);

        // Keep the original object alive so the file system cannot recycle its identity.
        var movedPath = Path.Join(common.FullName, "Moved");
        Directory.Move(original.FullName, movedPath);
        original = new DirectoryInfo(movedPath);
        common.CreateSubdirectory("Example");
        var replacement = await ReadCandidateAsync();
        Assert.Equal(first.Root, replacement.Root);
        Assert.NotEqual(first.RootIdentity, replacement.RootIdentity);

        await WriteManifestAsync("Moved");
        var moved = await ReadCandidateAsync();
        Assert.Equal(original.FullName, moved.Root);
        Assert.Equal(first.RootIdentity, moved.RootIdentity);
    }

    [Fact]
    public async Task UnavailableManifestIsReportedAndNeverReplacedByAPreviousResult()
    {
        _sandbox.CreateSubdirectory(Path.Join("steamapps", "common", "Example"));
        await WriteManifestAsync("Example");
        var first = await ReadCandidateAsync();

        if (OperatingSystem.IsWindows())
        {
            using var held = File.Open(Manifest, FileMode.Open, FileAccess.Read, FileShare.None);
            var busy = await ReSteamReader.ReadAsync(42, [_sandbox.FullName]);
            Assert.Empty(busy.Candidates);
            Assert.Equal(ReEvidenceStatus.Busy, Assert.Single(busy.Problems));
        }

        File.Delete(Manifest);
        Directory.CreateDirectory(Manifest);
        var wrongType = await ReSteamReader.ReadAsync(42, [_sandbox.FullName]);
        Assert.Empty(wrongType.Candidates);
        Assert.Equal(ReEvidenceStatus.UnsafePath, Assert.Single(wrongType.Problems));
        Directory.Delete(Manifest);
        await WriteManifestAsync("Example");
        Assert.Equal(first.RootIdentity, (await ReadCandidateAsync()).RootIdentity);
    }

    [Fact]
    public async Task MaskedLibraryNameIsRejectedBeforeLookingForAManifest()
    {
        var masked = Path.Join(_sandbox.FullName, "test\u202Ebooks");
        var scan = await ReSteamReader.ReadAsync(42, [masked]);
        Assert.Empty(scan.Candidates);
        Assert.Equal(ReEvidenceStatus.UnsafePath, Assert.Single(scan.Problems));
    }

    public void Dispose() => _sandbox.Delete(recursive: true);
}
