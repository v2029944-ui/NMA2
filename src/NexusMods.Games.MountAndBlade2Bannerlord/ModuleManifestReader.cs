using NexusMods.Abstractions.Games;
using NexusMods.Hashing.xxHash3;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;

namespace NexusMods.Games.MountAndBlade2Bannerlord;

internal sealed class ModuleManifestReader(IFileStore files) : IModManifestReader
{
    public bool Accepts(RelativePath path) => path.FileName == BannerlordConstants.SubModuleFile;

    public async ValueTask<ModManifest?> ReadAsync(Hash hash, CancellationToken cancellationToken)
    {
        await using var stream = await files.GetFileStream(hash, token: cancellationToken);
        var module = Helpers.ReadModule(stream);
        if (module.IsOfficial) return null;
        return new ModManifest(Bannerlord.GameId, module.Id, module.Name, module.Version.ToString().TrimStart('v', 'V'));
    }
}
