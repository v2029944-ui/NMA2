using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>
/// Relative destinations from a trusted integration. A missing root disables its role.
/// This map cannot authorize an installation or describe a physical game directory.
/// </summary>
public sealed record ReGameDefinition(string Key, string LuaRoot, string? PakRoot)
{
    /// <summary>Required when inspecting an actual package. Mapping alone does not establish a rule version.</summary>
    public string? RulesVersion { get; init; }

    /// <summary>Alternative, non-overlapping archive roots mapped to the single Lua destination.</summary>
    public ImmutableArray<string> AdditionalLuaRoots { get; init; } = [];

    public ImmutableArray<ReLuaLayout> LuaLayouts { get; init; } = [];
    public ImmutableArray<string> ProtectedPakPrefixes { get; init; } = [];
    public ImmutableArray<string> ProtectedFileSha256 { get; init; } = [];

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(Key) && Key.Trim().Length == Key.Length && !Key.Any(char.IsControl) &&
        RePackagePath.IsValid(LuaRoot) &&
        (PakRoot is null || (RePackagePath.IsValid(PakRoot) && Disjoint(LuaRoot, PakRoot)));

    /// <summary>Map a previously classified name relative to its role root. Unknown roles have no destination.</summary>
    public string? Map(RePackageRole role, string relativePath)
    {
        if (!IsValid || !RePackagePath.IsValid(relativePath)) return null;

        var root = role switch
        {
            RePackageRole.Lua when relativePath.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) => LuaRoot,
            RePackageRole.Pak when relativePath.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) => PakRoot,
            _ => null,
        };
        if (root is null) return null;
        var target = root + "/" + relativePath;
        return RePackagePath.IsValid(target) ? target : null;
    }

    internal static bool Disjoint(string first, string second)
    {
        var left = first.Normalize() + "/";
        var right = second.Normalize() + "/";
        return !left.StartsWith(right, StringComparison.OrdinalIgnoreCase) &&
               !right.StartsWith(left, StringComparison.OrdinalIgnoreCase);
    }
}
