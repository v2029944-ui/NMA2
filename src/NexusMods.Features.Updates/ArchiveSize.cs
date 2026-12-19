using NexusMods.Sdk.Localization;

namespace NexusMods.Features.Updates;

internal static class ArchiveSize
{
    internal static string Format(long bytes) => LocalizedSize.Format(bytes, bytes >= 1024 ? "N1" : "0");
}
