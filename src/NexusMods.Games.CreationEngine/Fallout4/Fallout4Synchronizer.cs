using NexusMods.Games.CreationEngine.Abstractions;

namespace NexusMods.Games.CreationEngine.Fallout4;

public sealed class Fallout4Synchronizer : ACreationEngineSynchronizer
{
    public Fallout4Synchronizer(IServiceProvider provider, ICreationEngineGame game) : base(provider, game)
    {
        RegisterConfiguration(new LooseFilesConfiguration());
    }
}
