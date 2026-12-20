namespace NexusMods.Networking.HttpDownloader;

/// <summary>One allowance shared by HEAD, GET, response retries and transport retries.
/// The deadline bounds retries, never a healthy, long running transfer.</summary>
internal sealed class DownloadBudget(Func<bool>? accountIsCurrent, TimeProvider clock)
{
    internal static readonly HttpRequestOptionsKey<DownloadBudget> Key = new("NMA2.DownloadBudget");
    private static readonly TimeSpan RetryWindow = TimeSpan.FromMinutes(2);
    private long? _start;
    private int _requests;

    internal void CheckAccount()
    {
        if (accountIsCurrent?.Invoke() == false)
            throw new InvalidOperationException("The download account changed. Request a new download link.");
    }

    internal bool CanRetry(TimeSpan delay) =>
        _requests < 8 && (!_start.HasValue || clock.GetElapsedTime(_start.Value) + delay <= RetryWindow);

    internal void Begin(HttpRequestMessage request)
    {
        CheckAccount();
        if (!CanRetry(TimeSpan.Zero)) throw new IOException("Download retry limit reached.");
        _start ??= clock.GetTimestamp();
        _requests++;
        request.Options.Set(Key, this);
    }
}
