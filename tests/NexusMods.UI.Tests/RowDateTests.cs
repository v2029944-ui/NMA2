using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Controls.Filters;
using NexusMods.App.UI.Controls.TreeDataGrid.Filters;
using NexusMods.App.UI.Extensions;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class RowDateTests(AvaloniaApp app)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DateTextAndFiltersStayCurrentAcrossActivation(bool readBeforeActivation)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(() =>
        {
            var today = DateTimeOffset.Now;
            var earlier = today.AddDays(-2);
            using var component = new DateComponent(earlier);
            using var later = new DateComponent(today);
            var text = earlier.FormatDate(today);
            Assert.True(component.CompareTo(later) < 0);
            Assert.Equal(FilterResult.Pass, component.MatchesFilter(new Filter.DateRangeFilter(earlier, today)));
            Assert.Equal(FilterResult.Fail, component.MatchesFilter(new Filter.DateRangeFilter(today, today)));
            var initial = readBeforeActivation ? component.FormattedValue : null;
            using (component.Activate())
            {
                Assert.Equal(text, component.FormattedValue.Value);
                if (initial != null) Assert.Same(initial, component.FormattedValue);
                Assert.Equal(FilterResult.Pass, component.MatchesFilter(new Filter.TextFilter(text)));
                Assert.Equal(FilterResult.Fail, component.MatchesFilter(new Filter.TextFilter("unknown-date")));
            }

            var display = component.FormattedValue;
            component.Value.Value = DateTimeOffset.UnixEpoch;
            using (component.Activate())
            {
                Assert.Same(display, component.FormattedValue);
                Assert.Equal("-", component.FormattedValue.Value);
                Assert.Equal(FilterResult.Fail, component.MatchesFilter(new Filter.TextFilter(text)));
            }
            return Task.CompletedTask;
        });
    }
}
