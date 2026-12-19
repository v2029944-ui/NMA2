using NexusMods.Abstractions.Loadouts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.Networking.ModUpdates;

namespace NexusMods.Features.Updates;

public sealed record ModRelation(Guid Id, ulong Primary, ulong Partner, string PrimaryName, string PartnerName,
    RelationKind Kind, FollowRule Mode, string Minimum)
{
    public string Key => UpdateRecords.Relations + Id;

    internal ModRelation Advance(IReadOnlyList<VersionChange> changes)
    {
        ulong Next(ulong file) => changes.FirstOrDefault(c => c.From == file && c.Sites.Count > 0)?.To ?? file;
        return this with { Primary = Next(Primary), Partner = Next(Partner) };
    }

    public string Label => Kind switch
    {
        RelationKind.Translation => UiText.RTranslation,
        RelationKind.Dependency => UiText.RDependency,
        _ => UiText.RCompanion,
    };

    public string RuleText => Mode switch
    {
        FollowRule.Together => UiText.RTogether,
        FollowRule.Wait => UiText.RWait,
        _ => UiText.RNotify,
    };
}
