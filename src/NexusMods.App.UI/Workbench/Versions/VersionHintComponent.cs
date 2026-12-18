using System.Runtime.CompilerServices;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Controls.Filters;
using NexusMods.App.UI.Controls.TreeDataGrid.Filters;

namespace NexusMods.App.UI.Workbench;

public sealed class VersionHintComponent : AValueComponent<VersionHint>, IItemModelComponent<VersionHintComponent>,
    IComparable<VersionHintComponent>, IEquatable<VersionHintComponent>
{
    public VersionHintComponent(VersionHint value, R3.Observable<VersionHint> changes) : base(value, changes) { }
    internal VersionHintComponent(VersionHint value) : base(value) { }

    public static readonly ComponentKey Key = ComponentKey.From("Nma2_VersionAction");

    // The target can change while a row is selected. Keep component identity
    // stable and use creation order to break ties between equal targets.
    private static long _sequence;
    private readonly long _order = Interlocked.Increment(ref _sequence);

    public int CompareTo(VersionHintComponent? other)
    {
        if (other is null) return 1;
        if (ReferenceEquals(this, other)) return 0;
        var byVersion = string.CompareOrdinal(Value.Value.Target, other.Value.Value.Target);
        return byVersion != 0 ? byVersion : _order.CompareTo(other._order);
    }

    public bool Equals(VersionHintComponent? other) => ReferenceEquals(this, other);
    public override bool Equals(object? obj) => ReferenceEquals(this, obj);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);

    public static bool operator ==(VersionHintComponent? left, VersionHintComponent? right) => ReferenceEquals(left, right);
    public static bool operator !=(VersionHintComponent? left, VersionHintComponent? right) => !ReferenceEquals(left, right);
    public static bool operator <(VersionHintComponent? left, VersionHintComponent? right) =>
        Comparer<VersionHintComponent>.Default.Compare(left, right) < 0;

    public static bool operator >(VersionHintComponent? left, VersionHintComponent? right) => right < left;
    public static bool operator <=(VersionHintComponent? left, VersionHintComponent? right) => !(right < left);
    public static bool operator >=(VersionHintComponent? left, VersionHintComponent? right) => !(left < right);

    public FilterResult MatchesFilter(Filter filter) => filter switch
    {
        Filter.UpdateAvailableFilter available => Value.Value.Update == available.ShowWithUpdates ?
            FilterResult.Pass : FilterResult.Fail,
        Filter.VersionFilter version when Value.Value.Target.Contains(version.VersionPattern, StringComparison.OrdinalIgnoreCase) =>
            FilterResult.Pass,
        _ => FilterResult.Indeterminate,
    };
}
