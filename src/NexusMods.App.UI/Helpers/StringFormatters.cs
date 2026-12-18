using NexusMods.Sdk.Localization;
using NexusMods.App.UI.Resources;

namespace NexusMods.App.UI.Helpers;

/// <summary>
/// Class that helps you format file sizes as strings.
/// </summary>
public static class StringFormatters
{
    /// <summary>
    /// Formats the file size as a string.
    /// </summary>
    /// <param name="currentBytes">The currently downloaded number of bytes.</param>
    /// <param name="totalBytes">The total number of downloaded bytes.</param>
    /// <remarks>Complete number of downloaded bytes.</remarks>
    public static string ToSizeString(long currentBytes, long totalBytes)
    {
        var currentBytesStr = LocalizedSize.Format(currentBytes);
        var totalBytesStr = LocalizedSize.Format(totalBytes);
        return $"{currentBytesStr} / {totalBytesStr}";
    }

    public static string ToThroughputString(long throughput, TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero) return Language.Downloads_Speed_Inactive;
        return LocalizedSize.PerSecond(LocalizedSize.Format(throughput / interval.TotalSeconds));
    }

    /// <summary>
    /// Formats the seconds remaining in format '0 mins', '0 secs' etc.
    /// </summary>
    /// <param name="secondsRemaining">Seconds remaining</param>
    /// <remarks>Complete number of downloaded bytes.</remarks>
    public static string ToTimeRemainingShort(int secondsRemaining)
    {
        return secondsRemaining switch
        {
            < 60 => string.Format(Language.StringFormatters__SecondsRemaining_secs, secondsRemaining),
            >= 60 and < 3600 => string.Format(Language.StringFormatters__MinutesRemaining_mins, secondsRemaining / 60),
            >= 3600 => string.Format(Language.StringFormatters__HoursRemaining__hours, secondsRemaining / 3600)
        };
    }

    /// <summary>
    /// Formats the 'In Progress' title in Downloads Menu.
    /// </summary>
    /// <param name="itemCount">Number of items in the menu.</param>
    public static string ToDownloadsInProgressTitle(int itemCount)
    {
        return string.Format(Language.StringFormatters__In_progress__numDownloads, itemCount);
    }
}
