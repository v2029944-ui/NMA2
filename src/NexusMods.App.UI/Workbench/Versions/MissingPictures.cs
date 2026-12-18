namespace NexusMods.App.UI.Workbench;

/// <summary>
/// Avoid retrying a missing public image as every visible row is recycled. A changed URL
/// gets a new cache key. No account information or full URL is retained.
/// </summary>
internal sealed class MissingPictures
{
    private const int Capacity = 256;
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);
    private readonly Dictionary<string, long> _missing = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly TimeProvider _clock;

    public MissingPictures() : this(TimeProvider.System) { }
    internal MissingPictures(TimeProvider clock) => _clock = clock;

    public bool Contains(string key)
    {
        lock (_gate)
        {
            if (!_missing.TryGetValue(key, out var since)) return false;
            if (_clock.GetElapsedTime(since) < RetryAfter) return true;
            _missing.Remove(key);
            return false;
        }
    }

    public void Record(string key)
    {
        lock (_gate)
        {
            if (_missing.Count >= Capacity)
                _missing.Remove(_missing.MinBy(static item => item.Value).Key);
            _missing[key] = _clock.GetTimestamp();
        }
    }
}
