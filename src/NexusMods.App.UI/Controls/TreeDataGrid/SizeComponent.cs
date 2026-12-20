using NexusMods.Sdk.Localization;
using JetBrains.Annotations;
using NexusMods.App.UI.Controls.Filters;
using NexusMods.App.UI.Controls.TreeDataGrid.Filters;
using NexusMods.Paths;
using R3;

namespace NexusMods.App.UI.Controls;

/// <summary>
/// Component for <see cref="Size"/>.
/// </summary>
[PublicAPI]
public sealed class SizeComponent : AFormattedValueComponent<Size>, IItemModelComponent<SizeComponent>, IComparable<SizeComponent>
{
    /// <inheritdoc/>
    public int CompareTo(SizeComponent? other) => Value.Value.CompareTo(other?.Value.Value ?? Size.Zero);

    private static string _FormatValue(Size value) => LocalizedSize.Compact(value.Value);

    /// <inheritdoc/>
    protected override string FormatValue(Size value) => _FormatValue(value);

    /// <inheritdoc/>
    public SizeComponent(
        Size initialValue,
        IObservable<Size> valueObservable,
        bool subscribeWhenCreated = false) : base(initialValue, _FormatValue(initialValue), valueObservable,
        subscribeWhenCreated
    )
    {
    }

    /// <inheritdoc/>
    public SizeComponent(
        Size initialValue,
        Observable<Size> valueObservable,
        bool subscribeWhenCreated = false) : base(initialValue, _FormatValue(initialValue), valueObservable,
        subscribeWhenCreated
    )
    {
    }

    /// <inheritdoc/>
    public SizeComponent(Size value) : base(value, _FormatValue(value))
    {
    }

    /// <inheritdoc/>
    public FilterResult MatchesFilter(Filter filter)
    {
        return filter switch
        {
            Filter.SizeRangeFilter sizeFilter =>
                (Value.Value >= sizeFilter.MinSize && Value.Value <= sizeFilter.MaxSize)
                ? FilterResult.Pass : FilterResult.Fail,
            Filter.TextFilter textFilter => MatchesText(textFilter)
                ? FilterResult.Pass : FilterResult.Fail,
            _ => FilterResult.Indeterminate // Default: no opinion
        };
    }

    private bool MatchesText(Filter.TextFilter filter)
    {
        var comparison = filter.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var size = Value.Value;
        return FormattedValue.Value.Contains(filter.SearchText, comparison)
            || LocalizedSize.MatchesUnitAlias(size.Value, filter.SearchText, comparison);
    }
}
