using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Hashing.xxHash3;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Games.CreationEngine.Fallout4;

/// <summary>Change only the Archive keys used for loose assets. Preserve unrelated edits on removal.</summary>
internal sealed class LooseFilesConfiguration : IIntrinsicFile
{
    public GamePath Path => new(LocationId.Preferences, "Fallout4Custom.ini");
    private const string Saved = "; NMA2 previous | ";
    private const string Section = "; NMA2 added Archive";
    private const string Settings = "; NMA2 loose files";
    private const string Invalidate = "bInvalidateOlderFiles=1";
    private const string Directories = "sResourceDataDirsFinal=";

    private static bool IsAsset(GamePath path)
    {
        if (!path.InFolder(KnownPaths.Data)) return false;
        var folder = path.Path.DropFirst(1).TopParent.ToString();
        return KnownPaths.CommonTopLevelFolders.Contains(folder, StringComparer.OrdinalIgnoreCase);
    }

    public Task<byte[]?> RenderAsync(Loadout.ReadOnly loadout, IReadOnlyDictionary<GamePath, SyncNode> files,
        IReadOnlyDictionary<GamePath, Hash> previouslyManaged, byte[]? current)
    {
        var enabled = files.Any(p => p.Value.Loadout.HaveEntityId && IsAsset(p.Key));
        if (!enabled && !previouslyManaged.Keys.Any(IsAsset)) return Task.FromResult<byte[]?>(null);
        var (text, encoding) = PluginsFile.Decode(current);
        var result = Merge(text, enabled);
        if (result == text) return Task.FromResult<byte[]?>(null);
        return Task.FromResult<byte[]?>(PluginsFile.Encode(result, encoding));
    }

    private static string Merge(string text, bool enabled)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (text.Length == 0) newline = Environment.NewLine;
        var lines = text.Split(newline).ToList();
        var trailing = lines[^1].Length == 0;
        if (trailing) lines.RemoveAt(lines.Count - 1);
        var marker = lines.IndexOf(Settings);
        if (marker >= 0 && marker + 2 < lines.Count && lines[marker + 1] == Invalidate && lines[marker + 2] == Directories)
        {
            lines.RemoveRange(marker, 3);
            for (var i = 0; i < lines.Count; i++)
                if (lines[i].StartsWith(Saved, StringComparison.Ordinal)) lines[i] = lines[i][Saved.Length..];
            var section = lines.IndexOf(Section);
            if (section >= 0 && section + 1 < lines.Count && lines[section + 1] == "[Archive]")
            {
                var empty = section + 2 == lines.Count || lines[section + 2].TrimStart().StartsWith('[');
                lines.RemoveRange(section, empty ? 2 : 1);
            }
        }

        if (enabled)
        {
            var section = lines.FindIndex(l => l.Trim().Equals("[Archive]", StringComparison.OrdinalIgnoreCase));
            if (section < 0)
            {
                lines.Add(Section);
                lines.Add("[Archive]");
                section = lines.Count - 1;
            }
            var index = section + 1;
            for (; index < lines.Count && !lines[index].TrimStart().StartsWith('['); index++)
            {
                var key = lines[index].Split('=', 2)[0].Trim();
                if (key.Equals("bInvalidateOlderFiles", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("sResourceDataDirsFinal", StringComparison.OrdinalIgnoreCase))
                    lines[index] = Saved + lines[index];
            }
            lines.InsertRange(index, [Settings, Invalidate, Directories]);
        }
        return string.Join(newline, lines) + (trailing && lines.Count > 0 ? newline : "");
    }
}
