using NexusMods.App.UI.Workbench;
using NexusMods.MnemonicDB.Abstractions;

namespace NexusMods.UI.Tests;

public sealed class HintSortTests
{
    [Fact]
    public void EqualVersionTargetsKeepDistinctRowsAndAnUpdatedRowKeepsItsIdentity()
    {
        var hint = new VersionHint(EntityId.From(123), "1.0", "1.1", true);
        using var first = new VersionHintComponent(hint);
        using var second = new VersionHintComponent(hint);
        var selected = new HashSet<VersionHintComponent> { first, second };
        Assert.Equal(2, selected.Count);
        Assert.NotEqual(first, second);
        Assert.True(first != second);
        Assert.True(first < second);
        Assert.True(second >= first);
        Assert.True(first > null);
        Assert.True(null < second);
        var same = first;
        Assert.True(first == same);
        Assert.True(first <= same);
        Assert.Equal(0, first.CompareTo(same));
        Assert.True(first.Equals((object)same));

        first.Value.Value = hint with { Target = "2.0" };
        Assert.True(first > second);
        Assert.Contains(first, selected);
        Assert.Contains(second, selected);
        Assert.Equal(new[] { second, first }, selected.Order().ToArray());
    }
}
