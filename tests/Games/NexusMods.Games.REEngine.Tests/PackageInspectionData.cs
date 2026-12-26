using System.Security.Cryptography;
using System.Text;

namespace NexusMods.Games.REEngine.Tests;

internal static class PackageInspectionData
{
    internal const string Main = "framework/scripts/Pilot.lua";
    internal const string Digest = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    internal static readonly ReGameDefinition Game = new("sample", "framework/scripts", "addons")
    {
        RulesVersion = "1",
        ProtectedPakPrefixes = ["base_"],
    };
    internal static readonly RePackageOrigin Local = new(null, ExplicitSelection: true);

    internal static RePackageEntry Item(string name, long size = 1) => new(0, name, ReEntryKind.File, size, Digest);
    internal static RePackageEntry Folder(string name) => new(0, name, ReEntryKind.Directory, 0, null);

    internal static RePackageEntry Ini(string text, string name = "modinfo.ini") =>
        Manifest(Encoding.UTF8.GetBytes(text), name);

    internal static RePackageEntry Manifest(byte[] bytes, string name = "modinfo.ini") =>
        new(0, name, ReEntryKind.File, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))) { DescriptionBytes = bytes };

    internal static RePackageTree Tree(params RePackageEntry[] entries) =>
        new(Digest, entries.Select((entry, index) => entry with { Ordinal = index }).ToArray(), Complete: true);

    internal static RePackagePlan Inspect(params RePackageEntry[] entries) =>
        RePackageInspector.Inspect(Game, Tree(entries), Local);
}
