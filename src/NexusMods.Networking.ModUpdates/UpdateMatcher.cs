using System.Runtime.InteropServices;

namespace NexusMods.Networking.ModUpdates;

/// <summary>
/// Compare two files on the same mod page. Upload chronology is checked by the caller.
/// Version-like renames additionally require a higher numeric version for an update.
/// </summary>
public static partial class UpdateMatcher
{
    private enum Match : byte { Different, Exact, RenamedNewer, RenamedOlder }

    [LibraryImport("nma2_match", EntryPoint = "nma2_match_update_v1", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static partial byte MatchNative(string a, string? versionA, string b, string? versionB);

    [LibraryImport("nma2_match", EntryPoint = "nma2_requirement_v1", StringMarshalling = StringMarshalling.Utf8)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static partial byte RequirementNative(string installed, string minimum);

    public static bool? MeetsRequirement(string? version, string minimum)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Length > 512 || minimum.Length > 512 ||
            version.Contains('\0') || minimum.Contains('\0') || !NativeAvailable) return null;
        return RequirementNative(version, minimum) switch { 1 => false, 2 => true, _ => null };
    }

    private static readonly bool NativeAvailable = File.Exists(Path.Combine(AppContext.BaseDirectory,
        OperatingSystem.IsWindows() ? "nma2_match.dll" :
        OperatingSystem.IsMacOS() ? "libnma2_match.dylib" : "libnma2_match.so"));

    public static bool IsUpdate(string? oldName, string? oldVersion, string? newName, string? newVersion)
        => Compare(oldName, oldVersion, newName, newVersion) is Match.Exact or Match.RenamedNewer;

    public static bool IsSameFile(string? a, string? versionA, string? b, string? versionB)
        => Compare(a, versionA, b, versionB) is Match.Exact or Match.RenamedNewer or Match.RenamedOlder;

    private static Match Compare(string? a, string? versionA, string? b, string? versionB)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b) ||
            a.Contains('\0') || b.Contains('\0') || versionA?.Contains('\0') == true || versionB?.Contains('\0') == true)
            return Match.Different;

        if (NativeAvailable) return (Match)MatchNative(a, versionA, b, versionB);

        // Developer builds can still run the upstream strict comparison before Cargo is installed.
        // Publishing NMA2 requires both native artifacts.
        var normalized = FuzzySearch.NormalizeFileName(a, versionA);
        return normalized.Length > 0 && normalized.Equals(FuzzySearch.NormalizeFileName(b, versionB), StringComparison.OrdinalIgnoreCase)
            ? Match.Exact
            : Match.Different;
    }
}
