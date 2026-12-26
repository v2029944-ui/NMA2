namespace NexusMods.Games.REEngine;

internal static class RePackageLimits
{
    internal const int Entries = 100_000;
    internal const long Total = 16L * 1024 * 1024 * 1024;
    internal const long Entry = 4L * 1024 * 1024 * 1024;
    internal const int Description = 512 * 1024;
    internal const int Descriptions = 8 * 1024 * 1024;
    internal const int Cover = 8 * 1024 * 1024;
    internal const int EncodedName = 1024 * 1024;
}
