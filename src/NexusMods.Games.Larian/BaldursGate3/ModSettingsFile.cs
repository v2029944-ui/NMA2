using System.Text;
using System.Xml;
using System.Xml.Linq;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Games.Generic;
using NexusMods.Games.Larian.BaldursGate3.Utils.LsxXmlParsing;
using NexusMods.Games.Larian.BaldursGate3.Utils.PakParsing;
using NexusMods.Hashing.xxHash3;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Resources;
using Polly;
using static NexusMods.Games.Larian.BaldursGate3.Utils.LsxXmlParsing.LsxXmlFormat;

namespace NexusMods.Games.Larian.BaldursGate3;

internal sealed class ModSettingsFile(IServiceProvider services) : IIntrinsicFile
{
    private readonly IResourceLoader<Hash, Outcome<LspkPackageFormat.PakMetaData>> _metadata = Pipelines.GetMetadataPipeline(services);
    public GamePath Path => Bg3Constants.ModSettingsPath;

    internal static bool IsPak(GamePath path) => path.LocationId == Bg3Constants.ModsLocationId &&
                                                path.Extension == Bg3Constants.PakFileExtension;

    private async Task<MetaFileData?> ReadModule(GamePath path, Hash hash, Loadout.ReadOnly profile, bool previous)
    {
        LspkPackageFormat.PakMetaData package;
        try
        {
            var data = (await _metadata.LoadResourceAsync(hash, CancellationToken.None)).Data;
            if (data.Exception != null) throw data.Exception;
            package = data.Result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // During replacement the old archive may have been cleaned from the library.
            // Its previous copy still exists on disk before extraction.
            var file = profile.InstallationInstance.Locations.ToAbsolutePath(path);
            if (!previous || !file.FileExists)
                throw new InvalidDataException(string.Format(UiText.InvalidPakModule, path.FileName), ex);
            await using var old = file.Read();
            package = PakFileParser.ParsePakMeta(old);
        }

        if (package.IsOverride) return null;
        var meta = package.MetaFileData;
        var desc = meta.ModuleShortDesc;
        if (!Guid.TryParse(desc.Uuid, out var id) || id == Guid.Empty || string.IsNullOrWhiteSpace(desc.Folder))
            throw new InvalidDataException(string.Format(UiText.InvalidPakModule, path.FileName));
        return meta;
    }

    public async Task<byte[]?> RenderAsync(Loadout.ReadOnly loadout, IReadOnlyDictionary<GamePath, SyncNode> files,
        IReadOnlyDictionary<GamePath, Hash> previouslyManaged, byte[]? current)
    {
        var previousIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, hash) in previouslyManaged)
        {
            if (!IsPak(path)) continue;
            if (files.TryGetValue(path, out var next) && next.Loadout.HaveEntityId && next.Loadout.Hash == hash) continue;
            if (await ReadModule(path, hash, loadout, previous: true) is { } old)
                previousIds.Add(old.ModuleShortDesc.Uuid);
        }

        var active = new List<MetaFileData>();
        var paks = files.Where(p => IsPak(p.Key) && p.Value.Loadout.HaveEntityId)
            .OrderBy(p => ModuleOrder.Priority(loadout, p.Value.Loadout))
            .ThenBy(p => p.Key.Path.ToString(), StringComparer.OrdinalIgnoreCase);
        foreach (var (path, node) in paks)
        {
            if (await ReadModule(path, node.Loadout.Hash, loadout, previous: false) is { } module)
                active.Add(module);
        }
        if (active.Count == 0 && previousIds.Count == 0) return null;
        var sorted = ModuleOrder.Resolve(active, m => m.ModuleShortDesc.Uuid, m => m.Dependencies.Select(d => d.Uuid));
        return Merge(current, previousIds, sorted);
    }

    private static IEnumerable<XElement> Nodes(XElement parent, string id) =>
        parent.Elements("node").Where(node => (string?)node.Attribute("id") == id);

    private static string? Uuid(XElement node) =>
        (string?)node.Elements("attribute").FirstOrDefault(a => (string?)a.Attribute("id") == "UUID")?.Attribute("value");

    private static XElement Children(XElement node)
    {
        if (node.Element("children") is { } children) return children;
        var added = new XElement("children");
        node.Add(added);
        return added;
    }

    private static byte[] Merge(byte[]? current, HashSet<string> managed, MetaFileData[] modules)
    {
        XDocument document;
        try
        {
            if (current == null) document = XDocument.Parse(ModsettingsFileFormat.SerializeModsettingsLoadOrder([]));
            else
            {
                using var input = new MemoryStream(current, writable: false);
                using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = true });
                document = XDocument.Load(reader);
            }
        }
        catch (XmlException ex) { throw new InvalidDataException(UiText.InvalidModSettings, ex); }

        var region = document.Element("save")?.Elements("region").FirstOrDefault(r => (string?)r.Attribute("id") == "ModuleSettings");
        var root = region == null ? null : Nodes(region, "root").FirstOrDefault()?.Element("children");
        var mods = root == null ? null : Nodes(root, "Mods").FirstOrDefault();
        if (root == null || mods == null) throw new InvalidDataException(UiText.InvalidModSettings);
        var descriptions = Children(mods);
        // Patch 7+ reads Mods in sequence. Mirror older profiles' ModOrder only when already present.
        var order = Nodes(root, "ModOrder").FirstOrDefault() is { } existing ? Children(existing) : null;
        managed.UnionWith(modules.Select(m => m.ModuleShortDesc.Uuid));
        if (managed.Overlaps(DependencyUuidsToIgnore)) throw new InvalidDataException(UiText.InvalidModSettings);
        Nodes(descriptions, "ModuleShortDesc").Where(n => Uuid(n) is { } id && managed.Contains(id)).Remove();
        if (order != null) Nodes(order, "Module").Where(n => Uuid(n) is { } id && managed.Contains(id)).Remove();
        foreach (var mod in modules)
        {
            var desc = mod.ModuleShortDesc;
            if (string.IsNullOrWhiteSpace(desc.PublishHandle)) desc.PublishHandle = "0";
            if (string.IsNullOrWhiteSpace(desc.Version)) desc.Version = "0";
            descriptions.Add(XElement.Parse(SerializeModuleShortDesc(desc)));
            order?.Add(new XElement("node", new XAttribute("id", "Module"),
                new XElement("attribute", new XAttribute("id", "UUID"), new XAttribute("type", "FixedString"),
                    new XAttribute("value", desc.Uuid))));
        }

        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
            document.Save(writer);
        return output.ToArray();
    }
}
