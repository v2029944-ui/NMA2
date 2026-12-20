using System.Security.Cryptography;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Paths;

namespace NexusMods.DataModel.Tests;

public sealed class FragmentVerificationTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("nma2-fragment-");
    private AbsolutePath Root => FileSystem.Shared.FromUnsanitizedFullPath(_directory.FullName);

    [Fact]
    public async Task ReplacementBetweenReviewAndMoveSurvivesAndBlocksRetirement()
    {
        var stage = Root.Combine("stage.tmp");
        var kept = Root.Combine("stage.tmp.incomplete");
        await stage.WriteAllBytesAsync("part"u8.ToArray());
        var approved = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(stage.GetFullPath())));
        await stage.WriteAllBytesAsync("edit"u8.ToArray());
        File.Move(stage.GetFullPath(), kept.GetFullPath());
        await Assert.ThrowsAsync<IOException>(() => ApplyFiles.VerifyPreservedFragmentAsync(Root, kept, 9, approved));
        Assert.Equal("edit"u8.ToArray(), await File.ReadAllBytesAsync(kept.GetFullPath()));
        Assert.False(stage.FileExists);
    }

    [Fact]
    public async Task OnlyTheExactReviewedShortFragmentCanCompleteRecovery()
    {
        var kept = Root.Combine("stage.tmp.incomplete");
        var approved = Convert.ToHexString(SHA256.HashData("part"u8));
        await Assert.ThrowsAsync<IOException>(() => ApplyFiles.VerifyPreservedFragmentAsync(Root, kept, 9, approved));
        await kept.WriteAllBytesAsync("part"u8.ToArray());
        await Assert.ThrowsAsync<IOException>(() => ApplyFiles.VerifyPreservedFragmentAsync(Root, kept, 4, approved));
        await ApplyFiles.VerifyPreservedFragmentAsync(Root, kept, 9, approved);
        Assert.Equal("part"u8.ToArray(), await File.ReadAllBytesAsync(kept.GetFullPath()));
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
