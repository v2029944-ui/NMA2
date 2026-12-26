using NexusMods.Games.DragonsDogma2;
using Xunit;
using static NexusMods.Games.REEngine.RePackageIssueCode;
using static NexusMods.Games.REEngine.Tests.PackageInspectionData;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PackageTextBoundaryTests
{
    [Fact]
    public void UnicodeLineBoundariesCannotHideStructureInCommentsOrVisibleValues()
    {
        foreach (var separator in new[] { "\u2028", "\u2029", "\u0085" })
        {
            foreach (var prefix in new[] { "; annotation", "name=Pilot", "# heading" })
            {
                var plan = Inspect(Item(Main), Ini($"{prefix}{separator}option=variant\nhomepage=https://example.org/"));
                Assert.True(plan.HasBlockingIssues);
                Assert.Null(plan.Metadata.Homepage);
                Assert.Null(plan.Metadata.Name);
                Assert.Contains(plan.Issues, issue => issue.Code == UnsupportedMetadata);
            }
        }
    }

    [Fact]
    public void LineAndParagraphSeparatorsCannotBecomeNamesOrDestinations()
    {
        foreach (var symbol in new[] { "\u2028", "\u2029", "\u0085" })
        {
            var plan = Inspect(Item($"framework/scripts/show{symbol}second.lua"));
            Assert.True(plan.HasBlockingIssues);
            Assert.Contains(plan.Issues, issue => issue.Code == UnsafePath);
            Assert.Null(Assert.Single(plan.Items).Destination);
        }
    }

    [Fact]
    public void GamePolicyIdentifiesProtectedNamesAndKeepsMappedNamesRelative()
    {
        var definition = DragonsDogma2Game.Packages;
        Assert.Equal(DragonsDogma2Game.Installation.RulesVersion, definition.RulesVersion);
        var plan = RePackageInspector.Inspect(definition, Tree(Item("demo/reframework/autorun/Pilot.lua")), Local);
        Assert.True(plan.Complete);
        Assert.False(plan.HasBlockingIssues);
        Assert.Contains(plan.Issues, issue => issue.Code == LuaExecution);
        Assert.Equal("reframework/autorun/Pilot.lua", Assert.Single(plan.Items).Destination);
        foreach (var name in new[] { "re_chunk_000.pak", "pak_mods/RE_CHUNK_000.pak.patch_001.pak", "demo/re_chunk_001.pak" })
        {
            var blocked = RePackageInspector.Inspect(definition, Tree(Item(name)), Local);
            Assert.Contains(blocked.Issues, issue => issue.Code == Protected);
            Assert.True(blocked.HasBlockingIssues);
            Assert.Null(Assert.Single(blocked.Items).Destination);
        }
    }
}
