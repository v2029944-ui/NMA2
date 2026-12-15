using NexusMods.Paths;

namespace NexusMods.Sdk;

/// <summary>Portable mode keeps NMA2's default data under the executable directory.</summary>
public static class NmaPaths
{
    public static bool IsPortable => Environment.GetEnvironmentVariable("NMA2_PORTABLE") == "1";

    public static KnownPath SelectBase(KnownPath standard) => IsPortable ? KnownPath.EntryDirectory : standard;
}
