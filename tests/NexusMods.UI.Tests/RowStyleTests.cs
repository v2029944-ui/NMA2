using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Converters;

namespace NexusMods.UI.Tests;

public sealed class RowStyleTests
{
    [Fact]
    public void AFlagAssignedBeforeTheFirstBindingIsVisibleOnlyOnItsRow()
    {
        using var first = new CompositeItemModel<int>(1);
        using var second = new CompositeItemModel<int>(2);
        first.SetStyleFlag("IsActive", true);
        var styles = first.StyleFlags;
        Assert.Equal("IsActive", Assert.Single(styles));
        Assert.Same(styles, first.StyleFlags);
        Assert.NotSame(styles, second.StyleFlags);
        Assert.Empty(second.StyleFlags);
        Assert.True(IsActive(first));
        Assert.False(IsActive(second));

        first.SetStyleFlag("IsActive", false);
        second.SetStyleFlag("IsActive", true);
        Assert.Empty(styles);
        Assert.False(IsActive(first));
        Assert.True(IsActive(second));
    }

    [Fact]
    public void ExistingBindingsSeeEachChangeExactlyOnce()
    {
        using var row = new CompositeItemModel<int>(3);
        var styles = row.StyleFlags;
        var active = new List<bool>();
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(row.StyleFlags)) active.Add(IsActive(row));
        };
        row.SetStyleFlag("IsActive", false);
        row.SetStyleFlag("IsActive", true);
        row.SetStyleFlag("IsActive", true);
        row.SetStyleFlag("Second", true);
        row.SetStyleFlag("IsActive", false);
        row.SetStyleFlag("IsActive", false);
        Assert.Equal(new[] { true, true, false }, active);
        Assert.Same(styles, row.StyleFlags);
        Assert.Equal("Second", Assert.Single(styles));
    }

    private static bool IsActive(CompositeItemModel<int> row) =>
        Assert.IsType<bool>(CompositeStyleFlagConverter.Instance.Convert(
            row.StyleFlags, typeof(bool), "IsActive", System.Globalization.CultureInfo.InvariantCulture));
}
