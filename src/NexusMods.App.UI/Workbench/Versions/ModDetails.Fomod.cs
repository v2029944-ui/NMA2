using System.Xml;
using System.Xml.Linq;
using NexusMods.Hashing.xxHash3;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Library;

namespace NexusMods.App.UI.Workbench;

internal sealed partial record ModDetails
{
    private static XDocument ReadXml(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var xml = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 524288,
            IgnoreComments = true,
        });
        return XDocument.Load(xml);
    }

    internal static ModDetails? Fomod(byte[] bytes, string archive)
    {
        var root = ReadXml(bytes).Root;
        if (root == null || !root.Name.LocalName.Equals("fomod", StringComparison.OrdinalIgnoreCase)) return null;
        string Field(string name)
        {
            var text = root.Elements().FirstOrDefault(x =>
                x.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";
            return text.Length <= 160 && !text.Any(char.IsControl) ? text : "";
        }
        var title = Field("Name");
        var version = Field("Version");
        if (title.Length == 0 || version.Length == 0) return null;
        var author = Field("Author");
        var source = FromName(archive);
        var original = source.Family.StartsWith("download/", StringComparison.Ordinal) ? source.Family : Key(source.Name);
        // Several optional files can share the same FOMOD name. Require the same archive variant too.
        return new(title, $"fomod/{Key(title)}/{Key(author)}/{original}", version);
    }

    private static async Task<Hash?> ModuleImageAsync(LibraryArchive.ReadOnly archive, IFileStore store,
        (Hash Hash, string Path) config, CancellationToken token)
    {
        try
        {
            var doc = ReadXml(await store.Load(config.Hash, token).ConfigureAwait(false));
            var image = doc.Root?.Elements().FirstOrDefault(node =>
                node.Name.LocalName.Equals("moduleImage", StringComparison.OrdinalIgnoreCase));
            var path = image?.Attribute("path")?.Value.Trim().Replace('\\', '/');
            if (path is not { Length: > 0 and <= 512 } || path.StartsWith('/') ||
                path.Split('/').Any(segment => segment is "." or ".." or "") ||
                Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".webp")) return null;
            // Look up an existing archive entry only. The path never reaches the host file system.
            var target = config.Path[..^"fomod/ModuleConfig.xml".Length] + path;
            foreach (var child in archive.Children)
            {
                token.ThrowIfCancellationRequested();
                if (!child.Path.ToString().Replace('\\', '/').Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
                var file = child.AsLibraryFile();
                if (file.Size.Value is > 0 and <= 8388608) return file.Hash;
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException or InvalidDataException or KeyNotFoundException) { }
        return null;
    }
}
