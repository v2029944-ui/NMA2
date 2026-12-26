namespace NexusMods.Games.REEngine;

/// <summary>Validated once per inspection. No archive field can enable an additional layout.</summary>
internal sealed class RePackageRules
{
    private readonly string[] _lua;
    private readonly HashSet<string> _protected;

    private RePackageRules(ReGameDefinition game, string[] lua)
    {
        Definition = game;
        _lua = lua;
        _protected = game.ProtectedFileSha256.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    internal ReGameDefinition Definition { get; }

    internal static RePackageRules? Create(ReGameDefinition game)
    {
        if (!game.IsValid || string.IsNullOrWhiteSpace(game.RulesVersion) ||
            game.RulesVersion.Any(char.IsControl) || game.RulesVersion.Trim().Length != game.RulesVersion.Length ||
            game.AdditionalLuaRoots.IsDefault || game.LuaLayouts.IsDefault ||
            game.ProtectedPakPrefixes.IsDefault || game.ProtectedFileSha256.IsDefault)
        {
            return null;
        }

        string[] lua = [game.LuaRoot, .. game.AdditionalLuaRoots];
        string[] roots = game.PakRoot is null ? lua : [.. lua, game.PakRoot];
        for (var i = 0; i < roots.Length; i++)
        {
            if (!Canonical(roots[i])) return null;
            for (var j = 0; j < i; j++)
                if (!ReGameDefinition.Disjoint(roots[i], roots[j])) return null;
        }

        if (game.ProtectedPakPrefixes.Any(s => !Canonical(s) || s.Contains('/', StringComparison.Ordinal)) ||
            !game.ProtectedFileSha256.All(RePackageNames.IsSha256) || !game.LuaLayouts.All(ValidLayout))
        {
            return null;
        }

        return new RePackageRules(game, lua);
    }

    private static bool Canonical(string? value) =>
        value != null && string.Equals(RePackageNames.Relative(value), value, StringComparison.Ordinal);

    private static bool ValidLayout(ReLuaLayout layout)
    {
        if (layout is null || !Canonical(layout.EntryPoint) || layout.EntryPoint.Contains('/', StringComparison.Ordinal) ||
            !RePackageNames.HasExtension(layout.EntryPoint, ".lua") || layout.Dependencies.IsDefaultOrEmpty)
        {
            return false;
        }

        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return layout.Dependencies.All(name =>
            Canonical(name) && name.Contains('/', StringComparison.Ordinal) && RePackageNames.HasExtension(name, ".lua") &&
            unique.Add(RePackageNames.Key(name)));
    }

    internal bool Protected(string name, string? digest)
    {
        if (digest != null && _protected.Contains(digest)) return true;
        var file = RePackageNames.Leaf(name);
        return Definition.ProtectedPakPrefixes.Any(prefix => file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool Under(string name, string root) =>
        name.Length > root.Length && name[root.Length] == '/' && name.StartsWith(root, StringComparison.OrdinalIgnoreCase);

    internal string? ScriptRoot(string path)
    {
        foreach (var root in _lua)
            if (Under(path, root)) return root;
        return null;
    }

    private bool KnownTop(string folder)
    {
        foreach (var root in _lua)
            if (root.Equals(folder, StringComparison.OrdinalIgnoreCase) || Under(root, folder)) return true;
        return Definition.PakRoot is { } pak && (pak.Equals(folder, StringComparison.OrdinalIgnoreCase) || Under(pak, folder));
    }

    internal string? Wrapper(List<RePackagePart> parts, List<RePackageIssue> issues, CancellationToken token)
    {
        string? candidate = null;
        RePackagePart? wrapped = null;
        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            if (part.IsDirectory || part.Name is not { } name) continue;
            if (ScriptRoot(name) != null || (Definition.PakRoot is { } known && Under(name, known))) continue;
            var slash = name.IndexOf('/', StringComparison.Ordinal);
            if (slash < 0) continue;
            var tail = name[(slash + 1)..];
            if (ScriptRoot(tail) is null && !(Definition.PakRoot is { } pak && Under(tail, pak))) continue;
            candidate = name[..slash];
            wrapped = part;
            break;
        }

        if (candidate is null || wrapped is null) return null;
        var conflict = parts.Find(part => part.Name is not { } path ||
            (!Under(path, candidate) && !(part.IsDirectory && path.Equals(candidate, StringComparison.OrdinalIgnoreCase))));
        if (conflict is null && !KnownTop(candidate)) return candidate;
        issues.Add(new RePackageIssue(RePackageIssueCode.Ambiguous, RePackageSeverity.PreviewOnly, wrapped.Entry, conflict?.Entry));
        return null;
    }
}
