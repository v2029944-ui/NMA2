using System.Text;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Rules;
using NexusMods.Games.CreationEngine.Abstractions;
using NexusMods.Games.Generic;
using NexusMods.Hashing.xxHash3;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Games.CreationEngine;

public sealed class PluginsFile(ICreationEngineGame game) : IIntrinsicFile
{
    public GamePath Path => game.PluginsFile;
    internal sealed record Entry(string Name, bool Master, string[] Requires, ulong Priority);

    internal static bool IsPlugin(GamePath path) =>
        path.Parent == KnownPaths.Data && KnownCEExtensions.PluginFiles.Contains(path.Extension);

    internal static async Task<Entry> Read(ICreationEngineGame game, Loadout.ReadOnly loadout, GamePath path, SyncNodePart file)
    {
        var name = path.Path.FileName;
        try
        {
            var mod = await game.ParsePlugin(file.Hash, name) ?? throw new InvalidDataException();
            var master = mod.IsMaster || path.Extension != KnownCEExtensions.ESP;
            var required = mod.MasterReferences.Select(refMod => refMod.Master.FileName.String).ToArray();
            return new Entry(name.ToString(), master, required, ModuleOrder.Priority(loadout, file));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidDataException(string.Format(UiText.InvalidPlugin, name), ex);
        }
    }

    internal static async Task<HashSet<string>> ImplicitPlugins(ICreationEngineGame game, Loadout.ReadOnly loadout)
    {
        var skyrim = game is SkyrimSE.SkyrimSE;
        string[] defaults = skyrim
            ? ["Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"]
            : ["Fallout4.esm", "DLCRobot.esm", "DLCworkshop01.esm", "DLCCoast.esm", "DLCworkshop02.esm",
                "DLCworkshop03.esm", "DLCNukaWorld.esm", "DLCUltraHighResolution.esm"];
        var result = new HashSet<string>(defaults, StringComparer.OrdinalIgnoreCase);
        var ccc = loadout.InstallationInstance.Locations[LocationId.Game].Path / (skyrim ? "Skyrim.ccc" : "Fallout4.ccc");
        if (ccc.FileExists)
        {
            await using var stream = ccc.Read();
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync() is { } name)
                if (!string.IsNullOrWhiteSpace(name)) result.Add(name.Trim());
        }
        return result;
    }

    internal static (string Text, Encoding Encoding) Decode(byte[]? bytes)
    {
        if (bytes == null) return ("", new UTF8Encoding(false));
        foreach (var encoding in new Encoding[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode })
            if (bytes.AsSpan().StartsWith(encoding.Preamble))
                return (encoding.GetString(bytes.AsSpan(encoding.Preamble.Length)), encoding);

        var utf8 = new UTF8Encoding(false, true);
        try { return (utf8.GetString(bytes), utf8); }
        catch (DecoderFallbackException)
        {
            var legacy = CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback,
                DecoderFallback.ExceptionFallback)!;
            return (legacy.GetString(bytes), legacy);
        }
    }

    internal static byte[] Encode(string text, Encoding encoding)
    {
        var bytes = encoding.GetBytes(text);
        return encoding.Preamble.IsEmpty ? bytes : [.. encoding.Preamble, .. bytes];
    }

    internal static async Task<HashSet<string>> ActiveExternalPlugins(ICreationEngineGame game, Loadout.ReadOnly loadout,
        CancellationToken cancellationToken)
    {
        var active = await ImplicitPlugins(game, loadout);
        var config = loadout.InstallationInstance.Locations.ToAbsolutePath(game.PluginsFile);
        if (!config.FileExists) return active;
        await using var stream = config.Read();
        if (stream.Length > 16 * 1024 * 1024) throw new InvalidDataException(string.Format(UiText.ConfigTooLarge, config.FileName));
        var bytes = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        using var lines = new StringReader(Decode(bytes).Text);
        while (lines.ReadLine()?.Trim() is { } line)
            if (line.StartsWith('*')) active.Add(line[1..].Trim());
        return active;
    }

    public async Task<byte[]?> RenderAsync(Loadout.ReadOnly loadout, IReadOnlyDictionary<GamePath, SyncNode> files,
        IReadOnlyDictionary<GamePath, Hash> previouslyManaged, byte[]? current)
    {
        var mods = files.Where(pair => IsPlugin(pair.Key) && pair.Value.HaveLoadout &&
                                      pair.Value.SourceItemType == LoadoutSourceItemType.Loadout).ToArray();
        var managed = previouslyManaged.Keys.Where(IsPlugin).Select(p => p.Path.FileName.ToString())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (mods.Length == 0 && managed.Count == 0) return null;
        var implicitPlugins = await ImplicitPlugins(game, loadout);
        var entries = new List<Entry>();
        foreach (var (path, node) in mods)
        {
            var name = path.Path.FileName.ToString();
            managed.Add(name);
            if (!implicitPlugins.Contains(name)) entries.Add(await Read(game, loadout, path, node.Loadout));
        }

        var (text, encoding) = Decode(current);
        var external = new List<string>();
        var active = new HashSet<string>(entries.Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
        using var lines = new StringReader(text);
        while (lines.ReadLine() is { } line)
        {
            var trimmed = line.Trim();
            var name = trimmed.TrimStart('*').Trim();
            if (managed.Contains(name) || implicitPlugins.Contains(name) || trimmed == "# Generated by NMA2") continue;
            if (trimmed.StartsWith('*')) active.Add(name);
            external.Add(line);
        }

        foreach (var entry in entries)
        foreach (var master in entry.Requires)
        {
            if (!(active.Contains(master) || implicitPlugins.Contains(master)) ||
                !files.TryGetValue(KnownPaths.Data / master, out var found) ||
                (!found.HaveLoadout && (!found.HaveDisk || found.Actions.HasFlag(Actions.DeleteFromDisk))))
                throw new InvalidDataException(string.Format(UiText.RequiredPlugin, entry.Name, master));
        }

        var preferred = entries.OrderByDescending(e => e.Master).ThenBy(e => e.Priority)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var sorted = ModuleOrder.Resolve(preferred, e => e.Name, e => e.Requires);
        var newline = text.Contains("\n") && !text.Contains("\r\n") ? "\n" : "\r\n";
        var output = new StringBuilder();
        foreach (var line in external) output.Append(line).Append(newline);
        if (sorted.Length > 0) output.Append("# Generated by NMA2").Append(newline);
        foreach (var plugin in sorted) output.Append('*').Append(plugin.Name).Append(newline);
        return Encode(output.ToString(), encoding);
    }
}
