using JetBrains.Annotations;
using NexusMods.App.UI.Controls.Filters;
using NexusMods.App.UI.Controls.TreeDataGrid.Filters;
using NexusMods.App.UI.Extensions;
using NexusMods.UI.Sdk;
using R3;

namespace NexusMods.App.UI.Controls;

/// <summary>
/// Component for dates.
/// </summary>
[PublicAPI]
public class DateComponent : ReactiveR3Object, IItemModelComponent<DateComponent>, IComparable<DateComponent>
{
    public BindableReactiveProperty<DateTimeOffset> Value { get; }
    private BindableReactiveProperty<string>? _formattedValue;
    public BindableReactiveProperty<string> FormattedValue => _formattedValue ??= FormatFixedDate();

    private IDisposable? _activationDisposable;
    public DateComponent(DateTimeOffset initialValue, IObservable<DateTimeOffset> valueObservable, bool subscribeWhenCreated = false) : this(initialValue, valueObservable.ToObservable(), subscribeWhenCreated) { }
    public DateComponent(DateTimeOffset initialValue, Observable<DateTimeOffset> valueObservable, bool subscribeWhenCreated = false)
    {
        if (!subscribeWhenCreated)
        {
            Value = new BindableReactiveProperty<DateTimeOffset>(value: initialValue);
            _formattedValue = new BindableReactiveProperty<string>(
                initialValue.FormatDate(now: TimeProvider.System.GetLocalNow()), StringComparer.Ordinal);

            _activationDisposable = this.WhenActivated(valueObservable, static (self, valueObservable, disposables) =>
            {
                valueObservable.ObserveOnUIThreadDispatcher().CombineLatest(Tickers.Primary, static (value, now) => (value, now)).Subscribe(self, static (tuple, self) =>
                {
                    var (value, now) = tuple;
                    self.Value.Value = value;
                    self.FormattedValue.Value = value.FormatDate(now: now);
                }).AddTo(disposables);

                self.FormattedValue.Value = self.Value.Value.FormatDate(now: TimeProvider.System.GetLocalNow());
            });
        }
        else
        {
            Value = valueObservable.ToBindableReactiveProperty(initialValue);
            _formattedValue = Value.Select(static value => value.FormatDate(now: TimeProvider.System.GetLocalNow()))
                .ToBindableReactiveProperty(StringComparer.Ordinal, initialValue.FormatDate(now: TimeProvider.System.GetLocalNow()));

            _activationDisposable = this.WhenActivated(static (self, disposables) =>
            {
                Tickers.Primary.Subscribe(self, static (now, self) =>
                {
                    self.FormattedValue.Value = self.Value.Value.FormatDate(now: now);
                }).AddTo(disposables);

                self.FormattedValue.Value = self.Value.Value.FormatDate(now: TimeProvider.System.GetLocalNow());
            });
        }
    }

    public DateComponent(DateTimeOffset value)
    {
        Value = new BindableReactiveProperty<DateTimeOffset>(value: value);
    }

    // Sorting and date range filters use the raw value. Only a displayed cell or a text
    // search needs relative time formatting and a subscription to the shared clock.
    private BindableReactiveProperty<string> FormatFixedDate()
    {
        var text = new BindableReactiveProperty<string>(Value.Value.FormatDate(TimeProvider.System.GetLocalNow()), StringComparer.Ordinal);
        if (_isDisposed)
        {
            text.Dispose();
            return text;
        }

        _activationDisposable = this.WhenActivated(text, static (self, formatted, disposables) =>
        {
            // The ticker emits the current time as soon as a row is activated.
            Tickers.Primary.Subscribe((self, formatted), static (now, state) =>
            {
                state.formatted.Value = state.self.Value.Value.FormatDate(now);
            }).AddTo(disposables);
        });
        return text;
    }

    public int CompareTo(DateComponent? other) => DateTimeOffset.Compare(Value.Value, other?.Value.Value ?? DateTimeOffset.UnixEpoch);

    /// <inheritdoc/>
    public FilterResult MatchesFilter(Filter filter)
    {
        return filter switch
        {
            Filter.DateRangeFilter dateFilter =>
                (Value.Value >= dateFilter.StartDate && Value.Value <= dateFilter.EndDate)
                ? FilterResult.Pass : FilterResult.Fail,
            Filter.TextFilter textFilter => FormattedValue.Value.Contains(
                textFilter.SearchText,
                textFilter.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)
                ? FilterResult.Pass : FilterResult.Fail,
            _ => FilterResult.Indeterminate // Default: no opinion
        };
    }

    private bool _isDisposed;
    protected override void Dispose(bool disposing)
    {
        if (!_isDisposed)
        {
            if (disposing)
            {
                _activationDisposable?.Dispose();
                _formattedValue?.Dispose();
                Value.Dispose();
            }

            _isDisposed = true;
        }

        base.Dispose(disposing);
    }
}
