using static NexusMods.Games.REEngine.RePackageIssueCode;
using static NexusMods.Games.REEngine.RePackageSeverity;

namespace NexusMods.Games.REEngine;

internal sealed class RePackageLayout(RePackageRules rules, List<RePackageIssue> issues)
{
    private readonly List<(RePackagePart Part, string Name, string SourceRoot)> _scripts = [];
    private RePackagePart? _pak;

    internal void Assign(List<RePackagePart> parts, string? wrapper, bool complete, CancellationToken token)
    {
        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            if (part.IsDirectory || part.Name is null || part.Entry.Kind != ReEntryKind.File) continue;
            var name = wrapper is null ? part.Name : part.Name[(wrapper.Length + 1)..];
            part.Relative = name;
            if (Forbidden(part, name) || !complete || part.Entry.Flags != ReEntryTraits.None) continue;

            if (name.Equals("README.txt", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("modinfo.ini", StringComparison.OrdinalIgnoreCase))
            {
                part.Role = RePackageRole.Metadata;
                continue;
            }

            if (rules.ScriptRoot(name) is { } lua && RePackageNames.HasExtension(name, ".lua"))
            {
                var relative = name[(lua.Length + 1)..];
                if (Map(part, RePackageRole.Lua, relative)) _scripts.Add((part, relative, lua));
                continue;
            }

            if (rules.Definition.PakRoot is { } pak && RePackageRules.Under(name, pak) &&
                RePackageNames.HasExtension(name, ".pak"))
            {
                var relative = name[(pak.Length + 1)..];
                if (relative.Contains('/', StringComparison.Ordinal) || !Map(part, RePackageRole.Pak, relative)) continue;
                if (_pak != null) issues.Add(new RePackageIssue(Ambiguous, PreviewOnly, _pak.Entry, part.Entry));
                _pak ??= part;
                // A suffix alone never establishes the format. No PAK verifier is enabled in preview.
                issues.Add(new RePackageIssue(PakInvalid, PreviewOnly, part.Entry));
            }
        }

        if (complete) CheckComposition();
    }

    private bool Map(RePackagePart part, RePackageRole role, string relative)
    {
        var destination = rules.Definition.Map(role, relative);
        if (destination is null || RePackageNames.Relative(destination) is null)
        {
            issues.Add(new RePackageIssue(UnsafePath, Blocked, part.Entry));
            return false;
        }

        if (rules.Protected(destination, part.Entry.Sha256))
        {
            issues.Add(new RePackageIssue(Protected, Blocked, part.Entry));
            return false;
        }

        part.Role = role;
        part.Destination = destination;
        return true;
    }

    private bool Forbidden(RePackagePart part, string name)
    {
        var file = RePackageNames.Leaf(name);
        var dot = file.LastIndexOf('.');
        var extension = dot >= 0 ? file[dot..].ToUpperInvariant() : string.Empty;
        var blocked = false;
        if (rules.Protected(name, part.Entry.Sha256))
        {
            issues.Add(new RePackageIssue(Protected, Blocked, part.Entry));
            blocked = true;
        }

        if (extension is ".DLL" or ".EXE" or ".BAT" or ".CMD" or ".PS1" or ".PSM1" or ".COM" or ".MSI" or ".MSP" or
            ".SCR" or ".CPL" or ".SYS" or ".SO" or ".DYLIB" or ".ASI" or ".VBS" or ".JS" or ".WSF" or ".JAR" or
            ".SH" or ".REG" or ".LNK" or ".URL" or ".HTA" || file.Equals("ModuleConfig.xml", StringComparison.OrdinalIgnoreCase))
        {
            if (!part.Entry.Flags.HasFlag(ReEntryTraits.Executable))
                issues.Add(new RePackageIssue(NativeBlocked, Blocked, part.Entry));
            blocked = true;
        }

        if (extension is ".ZIP" or ".7Z" or ".RAR" or ".CAB" or ".TAR" or ".GZ")
        {
            if (!part.Entry.Flags.HasFlag(ReEntryTraits.NestedArchive))
                issues.Add(new RePackageIssue(Nested, Blocked, part.Entry));
            blocked = true;
        }

        return blocked;
    }

    private void CheckComposition()
    {
        if (_pak != null) issues.Add(new RePackageIssue(PakContent, Warning, _pak.Entry));
        if (_scripts.Count == 0)
        {
            if (_pak is null) issues.Add(new RePackageIssue(NoPayload, PreviewOnly));
            return;
        }

        var first = _scripts[0].Part.Entry;
        issues.Add(new RePackageIssue(LuaExecution, Warning, first));
        if (_pak != null) issues.Add(new RePackageIssue(Mixed, PreviewOnly, first, _pak.Entry));

        var direct = _scripts.Where(s => !s.Name.Contains('/', StringComparison.Ordinal)).Take(2).ToArray();
        if (direct.Length > 1)
        {
            issues.Add(new RePackageIssue(Ambiguous, PreviewOnly, direct[0].Part.Entry, direct[1].Part.Entry));
            return;
        }

        if (direct.Length == 1 && (_scripts.Count == 1 || Matches(direct[0].Name, direct[0].SourceRoot))) return;
        issues.Add(new RePackageIssue(LuaLayout, PreviewOnly, first));
    }

    private bool Matches(string entryPoint, string sourceRoot)
    {
        if (_scripts.Exists(s => !s.SourceRoot.Equals(sourceRoot, StringComparison.OrdinalIgnoreCase))) return false;
        var names = _scripts.Select(s => RePackageNames.Key(s.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count != _scripts.Count) return false;
        return rules.Definition.LuaLayouts.Any(layout =>
            layout.EntryPoint.Equals(entryPoint, StringComparison.OrdinalIgnoreCase) &&
            layout.Dependencies.Length == names.Count - 1 &&
            layout.Dependencies.All(name => names.Contains(RePackageNames.Key(name))));
    }
}
