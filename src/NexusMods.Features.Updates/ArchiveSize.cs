using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

internal static class ArchiveSize
{
    internal static string Format(long bytes) => LocalizedSize.Format(bytes, bytes >= 1024 ? "N1" : "0");
}
