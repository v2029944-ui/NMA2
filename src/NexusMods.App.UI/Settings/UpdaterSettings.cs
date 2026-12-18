using NexusMods.Sdk.Settings;

namespace NexusMods.App.UI.Settings;

public sealed record UpdaterSettings : ISettings
{
    public Version VersionToSkip { get; init; } = new(0, 0, 0);
    public bool CheckDaily { get; init; }
    public DateTimeOffset? LastAttempt { get; init; }
    public bool LastSucceeded { get; init; }
    public Version? Available { get; init; }

    // A second window may have read the clock before the first one reserved its check.
    // Allow a fresh attempt after a large clock correction, never for a slightly older timestamp.
    internal bool IsDue(DateTimeOffset now) =>
        CheckDaily && (LastAttempt is not { } last || (now - last).Duration() >= TimeSpan.FromDays(1));

    public static ISettingsBuilder Configure(ISettingsBuilder settingsBuilder) => settingsBuilder;
}
