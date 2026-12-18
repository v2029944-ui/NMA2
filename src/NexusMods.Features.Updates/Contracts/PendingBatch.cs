using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.App.UI.Workbench;

public sealed record PendingBatch(Guid Id, DateTimeOffset Started, ulong? Account, ulong? Profile,
    IReadOnlyList<PendingItem> Items, bool Remove, bool Snapshot, bool Retain, bool RepeatChoices, IReadOnlyList<ModRelation> Rules)
{
    internal bool Matches(IReadOnlyList<ModChoice> plan)
    {
        if (Items.Count != plan.Count) return false;
        var byFile = plan.ToDictionary(row => row.File.Key);
        return Items.All(item => byFile.TryGetValue(item.Source, out var row) && item.Matches(row));
    }

    public string Key => UpdateRecords.Pending + Id;
    public LoadoutId? SelectedProfile() => Profile.HasValue ? LoadoutId.From(EntityId.From(Profile.Value)) : null;
}
