using System.Globalization;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Controls.Filters;
using NexusMods.App.UI.Controls.TreeDataGrid.Filters;
using NexusMods.Paths;

namespace NexusMods.UI.Tests;

public sealed class SizeSearchTests
{
    [Fact]
    public void UnitAliasesFollowTheDisplayedScaleAndRespectCase()
    {
        using var below = new SizeComponent(Size.FromLong((1L << 30) - 1));
        using var at = new SizeComponent(Size.FromLong(1L << 30));
        Assert.Equal(FilterResult.Pass, below.MatchesFilter(new Filter.TextFilter("MB")));
        Assert.Equal(FilterResult.Fail, below.MatchesFilter(new Filter.TextFilter("GB")));
        Assert.Equal(FilterResult.Pass, at.MatchesFilter(new Filter.TextFilter("GB", CaseSensitive: true)));
        Assert.Equal(FilterResult.Pass, at.MatchesFilter(new Filter.TextFilter("gib")));
        Assert.Equal(FilterResult.Fail, at.MatchesFilter(new Filter.TextFilter("gb", CaseSensitive: true)));
        Assert.Equal(FilterResult.Fail, at.MatchesFilter(new Filter.TextFilter("MB")));
        Assert.Equal(FilterResult.Fail, at.MatchesFilter(new Filter.TextFilter("100 GB")));
    }

    [Fact]
    public void EnglishSearchKeepsTheRussianLabelAndLocalSearch()
    {
        var previous = CultureInfo.CurrentUICulture;
        var numbers = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ru-RU");
            using var size = new SizeComponent(Size.FromLong(1536L << 20));
            Assert.Equal("1,5 ГиБ", size.FormattedValue.Value);
            Assert.Equal(FilterResult.Pass, size.MatchesFilter(new Filter.TextFilter("1,5 ГиБ")));
            Assert.Equal(FilterResult.Pass, size.MatchesFilter(new Filter.TextFilter("гиб")));
            Assert.Equal(FilterResult.Pass, size.MatchesFilter(new Filter.TextFilter("gb")));
            Assert.Equal(FilterResult.Pass, size.MatchesFilter(new Filter.TextFilter("GiB")));
            Assert.Equal("1,5 ГиБ", size.FormattedValue.Value);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
            CultureInfo.CurrentCulture = numbers;
        }
    }
}
