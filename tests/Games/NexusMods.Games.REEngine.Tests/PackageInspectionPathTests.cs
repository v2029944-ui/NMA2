using Xunit;
using static NexusMods.Games.REEngine.RePackageIssueCode;
using static NexusMods.Games.REEngine.Tests.PackageInspectionData;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PackageInspectionPathTests
{
    [Fact]
    public void SourceCollisionsRetainBothNamesAndOrdinalsRegardlessOfOrder()
    {
        foreach (var (left, right) in new[]
                 {
                     (Item(Main), Item(Main)),
                     (Item(Main), Item(@"FRAMEWORK\Scripts\pilot.LUA")),
                     (Item("framework/scripts/café.lua"), Item("framework/scripts/cafe\u0301.lua")),
                     (Item("framework"), Item(Main)),
                     (Item("framework/scripts"), Folder("framework/scripts/")),
                     (Folder(@"framework\"), Folder("FRAMEWORK")),
                 })
        {
            foreach (var plan in new[] { Inspect(left, right), Inspect(right, left) })
            {
                Assert.True(plan.HasBlockingIssues);
                var collision = Assert.Single(plan.Issues, issue => issue.Code == Duplicate);
                Assert.NotNull(collision.Entry);
                Assert.NotNull(collision.Other);
                Assert.Equal(new[] { 0, 1 }, new[] { collision.Entry.Ordinal, collision.Other.Ordinal }.Order());
                Assert.Equal(new[] { left.Name, right.Name }.Order(StringComparer.Ordinal),
                    new[] { collision.Entry.Name, collision.Other.Name }.Order(StringComparer.Ordinal));
            }
        }
    }

    [Fact]
    public void DistinctTrustedSourceRootsCannotCollapseToOneDestinationOrItsParent()
    {
        var game = Game with { AdditionalLuaRoots = ["legacy"] };
        foreach (var entry in new[] { "legacy/pilot.lua", "legacy/Pilot.lua/sub.lua" })
        {
            var plan = RePackageInspector.Inspect(game, Tree(Item("Pack/" + Main), Item("Pack/" + entry)), Local);
            Assert.True(plan.HasBlockingIssues);
            Assert.Equal("Pack", plan.Wrapper);
            Assert.All(plan.Items, i => Assert.NotNull(i.Destination));
            var collision = Assert.Single(plan.Issues, i => i.Code == Duplicate);
            Assert.NotNull(collision.Entry);
            Assert.NotNull(collision.Other);
            Assert.NotEqual(collision.Entry.Name, collision.Other.Name);
            Assert.NotEqual(collision.Entry.Ordinal, collision.Other.Ordinal);
        }
    }

    [Fact]
    public void UnsafeNamesAreNotRepairedByRemovingAnOuterDirectory()
    {
        foreach (var path in new[]
                 {
                     "/path", @"\\server\share", @"\\?\C:\folder", "C:/path", @"C:drive", "dir/../escape",
                     "dir/./script", "dir//script", "folder/stream:secret", "CON.txt", "dir/AUX .lua", "com¹.ext",
                     "folder./file", "folder /file", "a\u001bb", "b\u202ec", "a\u200db", "unsafe\uFF0Fname",
                     "dir/SHORT~1.lua", "folder/file/", "folder/<name>", "dir/..", new string('a', 256),
                 })
        {
            var plan = Inspect(Item("Wrapper/" + Main), Item(path));
            Assert.True(plan.HasBlockingIssues);
            Assert.Null(plan.Wrapper);
            Assert.Contains(plan.Issues, i => i.Code == UnsafePath && i.Entry?.Name == path);
        }

        var link = Inspect(Item(Main), Item("README.txt") with { Kind = ReEntryKind.Link });
        Assert.Contains(link.Issues, i => i.Code == UnsafePath && i.Entry?.Name == "README.txt");
        var badDirectory = Inspect(Folder("bad//"), Item(Main));
        Assert.Contains(badDirectory.Issues, i => i.Code == UnsafePath);
    }

    [Fact]
    public void DepthLimitAppliesBeforeRemovingTheWrapper()
    {
        var path = Game.LuaRoot + "/" + string.Concat(Enumerable.Repeat("d/", 29)) + "leaf.lua";
        var boundary = Inspect(Item(path));
        Assert.DoesNotContain(boundary.Issues, i => i.Code == UnsafePath);
        Assert.Equal(path, Assert.Single(boundary.Items).Destination);
        Assert.Contains(Inspect(Item("Wrapper/" + path)).Issues, i => i.Code == UnsafePath);
    }

    [Fact]
    public void LateCollisionSurvivesTheFullEntryBudgetAndIncompleteResultsCannotAuthorizeTheSubset()
    {
        const int count = 100_000;
        var entries = Enumerable.Range(0, count).Select(i => Folder($"d/{i}") with { Ordinal = i }).ToArray();
        entries[0] = Item(Main);
        var longName = "zz/" + new string('x', 250);
        entries[^2] = Folder(longName) with { Ordinal = count - 2 };
        entries[^1] = Folder(longName) with { Ordinal = count - 1 };
        var observed = RePackageInspector.Inspect(Game, new RePackageTree(Digest, entries, Complete: true), Local);
        Assert.True(observed.Complete);
        Assert.True(observed.HasBlockingIssues);
        Assert.Equal(count, observed.Items.Length);
        var collision = Assert.Single(observed.Issues, i => i.Code == Duplicate);
        Assert.Equal(count - 2, collision.Entry?.Ordinal);
        Assert.Equal(count - 1, collision.Other?.Ordinal);
        Assert.Equal(longName, collision.Other?.Name);

        var excessive = RePackageInspector.Inspect(Game, new RePackageTree(Digest, [.. entries, Item("extra")], Complete: true), Local);
        Assert.False(excessive.Complete);
        Assert.Contains(excessive.Issues, i => i.Code == ArchiveLimit);
        var partial = RePackageInspector.Inspect(Game, new RePackageTree(null, [entries[0]], Complete: false), Local);
        Assert.True(partial.HasBlockingIssues);
        Assert.Null(partial.Sha256);
        Assert.Contains(partial.Issues, i => i.Code == ArchiveIncomplete);
    }
}
