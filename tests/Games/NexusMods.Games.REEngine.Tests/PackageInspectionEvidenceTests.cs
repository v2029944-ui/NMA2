using Xunit;
using static NexusMods.Games.REEngine.RePackageIssueCode;
using static NexusMods.Games.REEngine.Tests.PackageInspectionData;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PackageInspectionEvidenceTests
{
    [Fact]
    public void CompletenessRequiresEveryOrdinalAndDigestEvenForExcludedEntries()
    {
        foreach (var tree in new[]
                 {
                     Tree(Item(Main)) with { Complete = false },
                     Tree(Item(Main)) with { Sha256 = new string('g', 64) },
                     Tree(Item(Main), Item("README.txt") with { Sha256 = null }),
                     Tree(Item(Main), Ini("name=Unverified") with { DescriptionBytes = null }),
                     Tree(Item(Main), Ini("name=Wrong") with { Size = 9 }),
                     new RePackageTree(Digest, [Item(Main), Item("README.txt")], Complete: true),
                     new RePackageTree(Digest, [Item(Main) with { Ordinal = -1 }], Complete: true),
                     new RePackageTree(Digest, [Item(Main) with { Ordinal = 1 }], Complete: true),
                 })
        {
            var plan = RePackageInspector.Inspect(Game, tree, Local);
            Assert.True(plan.HasBlockingIssues);
            Assert.False(plan.Complete);
            Assert.Null(plan.Metadata.Name);
            Assert.Contains(plan.Issues, i => i.Code == ArchiveIncomplete);
        }
    }

    [Fact]
    public void UnreliableOrDangerousReaderEvidenceCannotBeClearedByASafeName()
    {
        foreach (var (flag, code) in new[]
                 {
                     (ReEntryTraits.Encrypted, Encrypted), (ReEntryTraits.Incomplete, ArchiveIncomplete),
                     (ReEntryTraits.Corrupted, Corrupt), (ReEntryTraits.Executable, NativeBlocked),
                     (ReEntryTraits.AmbiguousName, UnsafePath), (ReEntryTraits.NestedArchive, Nested),
                     ((ReEntryTraits)1024, ArchiveIncomplete),
                 })
        {
            var plan = Inspect(Item(Main), Item("README.txt") with { Flags = flag });
            Assert.True(plan.HasBlockingIssues);
            Assert.Contains(plan.Issues, i => i.Code == code);
            Assert.Equal(RePackageRole.Unknown, Assert.Single(plan.Items, i => i.Entry.Name == "README.txt").Role);
        }

        var invalid = Inspect(Item(Main), Item("LICENSE.txt") with { Kind = (ReEntryKind)99 });
        Assert.Contains(invalid.Issues, i => i.Code == UnsafePath);
    }

    [Fact]
    public void ByteLimitsUseActualIndividualAndAggregateBoundariesWithoutAllocatingLargePayloads()
    {
        const long max = 4L << 30;
        foreach (var size in new[] { max - 1, max })
        {
            var plan = Inspect(Item(Main, size), Item("LICENSE.txt", max), Item("README.txt", max), Item("other", max));
            Assert.True(plan.Complete);
            Assert.DoesNotContain(plan.Issues, i => i.Code == ArchiveLimit);
        }

        foreach (var blocked in new[]
                 {
                     Inspect(Item(Main, max + 1)),
                     Inspect(Item(Main, max), Item("B", max), Item("C", max), Item("D", max), Item("E", 1)),
                     Inspect(Item(Main, long.MaxValue)),
                 })
        {
            Assert.False(blocked.Complete);
            Assert.Contains(blocked.Issues, i => i.Code == ArchiveLimit);
        }

        Assert.Contains(Inspect(Item(Main, -1)).Issues, i => i.Code == Corrupt);
        Assert.Contains(Inspect(Item(Main) with { PackedSize = -1 }).Issues, i => i.Code == Corrupt);
        Assert.Contains(Inspect(Folder("A/") with { Size = 1 }).Issues, i => i.Code == Corrupt);
    }

    [Fact]
    public void EachDescriptionAndTheirSharedBudgetAreCheckedBeforeParsing()
    {
        const int max = 512 << 10;
        var full = Ini(";" + new string('a', max - 1));
        var almost = Ini(";" + new string('a', max - 2));
        Assert.True(Inspect(Item(Main), almost).Complete);
        Assert.True(Inspect(Item(Main), full).Complete);
        Assert.Contains(Inspect(Item(Main), Ini(";" + new string('a', max))).Issues, i => i.Code == ArchiveLimit);

        var descriptions = Enumerable.Range(0, 16).Select(i => full with { Name = $"{i}/modinfo.ini" }).ToArray();
        var atLimit = Inspect(descriptions);
        Assert.True(atLimit.Complete);
        Assert.Contains(atLimit.Issues, i => i.Code == Ambiguous);
        Assert.DoesNotContain(atLimit.Issues, i => i.Code == ArchiveLimit);
        var below = Inspect([.. descriptions.Take(15), almost]);
        Assert.True(below.Complete);
        var over = Inspect([.. descriptions, Ini(";")]);
        Assert.False(over.Complete);
        Assert.Contains(over.Issues, i => i.Code == ArchiveLimit);
    }

    [Fact]
    public void CancellationNeverReturnsAPartialSuccessAndTheNextAnalysisIsIndependent()
    {
        var tree = Tree(Item(Main));
        using var source = new CancellationTokenSource();
        source.Cancel();
        var cancelled = Assert.Throws<OperationCanceledException>(() => RePackageInspector.Inspect(Game, tree, Local, source.Token));
        Assert.Equal(source.Token, cancelled.CancellationToken);
        var fresh = RePackageInspector.Inspect(Game, tree, Local);
        Assert.True(fresh.Complete);
        Assert.False(fresh.HasBlockingIssues);
        Assert.Equal(Main, Assert.Single(fresh.Items).Destination);
    }
}
