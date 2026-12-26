using Xunit;
using static NexusMods.Games.REEngine.RePackageIssueCode;
using static NexusMods.Games.REEngine.Tests.PackageInspectionData;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PackageInspectionBoundaryTests
{
    [Fact]
    public void EncodedCyrillicHttpsPathIsNotAnEnvironmentPlaceholder()
    {
        const string link = "https://example.org/%D0%9C%D0%BE%D0%B4";
        var plan = Inspect(Item(Main), Ini("homepage=" + link));
        Assert.Equal(link, plan.Metadata.Homepage?.OriginalString);
        Assert.False(plan.HasBlockingIssues);
        var substitution = Inspect(Item(Main), Ini("homepage=https://example.org/%TEMP%/mod"));
        Assert.True(substitution.HasBlockingIssues);
        Assert.Null(substitution.Metadata.Homepage);
    }

    [Fact]
    public void CommentsCannotConcealAnotherInstructionWithAnUnsupportedDelimiter()
    {
        foreach (var line in new[] { "; comment\roption=unsafe", "# comment\0require=missing" })
        {
            var plan = Inspect(Item(Main), Ini(line + "\nhomepage=https://example.org"));
            Assert.True(plan.HasBlockingIssues);
            Assert.Contains(plan.Issues, i => i.Code == UnsupportedMetadata);
            Assert.Null(plan.Metadata.Homepage);
        }
    }

    [Fact]
    public void MissingFileDigestNeverYieldsADestinationForUnverifiedContent()
    {
        var unverified = Inspect(Item(Main) with { Sha256 = null });
        Assert.Contains(unverified.Issues, i => i.Code == ArchiveIncomplete);
        Assert.True(unverified.HasBlockingIssues);
        var entry = Assert.Single(unverified.Items);
        Assert.Equal(Main, entry.Entry.Name);
        Assert.Null(entry.Destination);
    }

    [Fact]
    public void IndependentCollisionWitnessesSurviveCorruptOrdinals()
    {
        var first = Item(Main);
        var second = Item("README.txt");
        var damaged = new RePackageTree(Digest, [first, first, second, second], Complete: true);
        var plan = RePackageInspector.Inspect(Game, damaged, Local);
        Assert.False(plan.Complete);
        Assert.Contains(plan.Issues, i => i.Code == ArchiveIncomplete);
        Assert.Contains(plan.Issues, i => i.Code == Duplicate && i.Entry?.Name == Main && i.Other?.Name == Main);
        Assert.Contains(plan.Issues, i => i.Code == Duplicate && i.Entry?.Name == second.Name && i.Other?.Name == second.Name);
    }
}
