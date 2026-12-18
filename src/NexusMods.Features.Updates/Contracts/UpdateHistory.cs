using System.Text.Json;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Library;

namespace NexusMods.App.UI.Workbench;

public sealed record UpdateHistory(Guid Id, DateTimeOffset Time, ulong Before, IReadOnlyList<VersionChange> Changes,
    DateTimeOffset? RetainUntil, IReadOnlyList<ModRelation> MovedLinks, DateTimeOffset? Undone = null)
{
    public int Profiles => Changes.SelectMany(x => x.Sites).DistinctBy(x => x.Profile).Count();
    public string Key => UpdateRecords.History + Id;
}
