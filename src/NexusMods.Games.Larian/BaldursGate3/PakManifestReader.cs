using NexusMods.Abstractions.Games;
using NexusMods.Games.Larian.BaldursGate3.Utils.LsxXmlParsing;
using NexusMods.Hashing.xxHash3;
using NexusMods.Paths;

namespace NexusMods.Games.Larian.BaldursGate3;

internal sealed class PakManifestReader(IServiceProvider services) : IModManifestReader
{
    public bool Accepts(RelativePath path) => path.Extension == Bg3Constants.PakFileExtension;

    public async ValueTask<ModManifest?> ReadAsync(Hash hash, CancellationToken cancellationToken)
    {
        var data = (await Pipelines.GetMetadataPipeline(services).LoadResourceAsync(hash, cancellationToken)).Data;
        if (data.Exception != null || data.Result.IsOverride) return null;
        var module = data.Result.MetaFileData.ModuleShortDesc;
        if (!Guid.TryParse(module.Uuid, out var id) || id == Guid.Empty || string.IsNullOrWhiteSpace(module.Folder) ||
            LsxXmlFormat.DependencyUuidsToIgnore.Contains(module.Uuid, StringComparer.OrdinalIgnoreCase)) return null;
        var v = module.SemanticVersion;
        var name = string.IsNullOrWhiteSpace(module.Name) ? module.Folder : module.Name;
        return new ModManifest(BaldursGate3.GameId, id.ToString("D"), name,
            v == default(LsxXmlFormat.ModuleVersion) ? "" : $"{v.Major}.{v.Minor}.{v.Patch}.{v.Build}");
    }
}
