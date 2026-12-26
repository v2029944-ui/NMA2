using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

// Library deletion and profile edits have to share a single commit and one basis.
internal interface IStagedRemoval
{
    void StageRemoval(ITransaction tx, IDb db, LoadoutItemGroupId[] groupIds);
}
