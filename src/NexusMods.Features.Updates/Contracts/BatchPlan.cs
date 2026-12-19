using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

/// <summary>The limits and defaults the user reviews before an update starts.</summary>
internal sealed class BatchPlan
{
    public BatchReview Review { get; }
    public IReadOnlySet<LibraryItemId> Requested { get; }
    public ModUse[] Profiles { get; }
    public int Targets { get; }
    public bool HasConflict { get; }
    public bool Snapshot { get; }
    public bool AllowCleanup { get; }
    public bool AllowRollback => AllowCleanup && !Snapshot && Profiles.Length > 0;
    public bool RemoveByDefault { get; }
    public bool RetainByDefault { get; }
    private readonly bool _repeat;
    private readonly Guid? _pending;

    public BatchPlan(BatchReview review, IEnumerable<ModChoice> requested, UpdatePreferences preferences,
        PendingBatch? pending)
    {
        Review = review;
        Requested = requested.Select(x => x.File.Id).ToHashSet();
        Targets = review.Choices.DistinctBy(x => x.Target).Count();
        Profiles = review.Choices.SelectMany(x => x.Installations).DistinctBy(x => x.Profile).ToArray();
        HasConflict = review.Choices.SelectMany(c => c.Installations.Select(i => (i.Profile, i.Parent, c.Target)))
            .GroupBy(x => x).Any(g => g.Count() > 1);
        Snapshot = Profiles.Length != 0 && (pending?.Snapshot ?? preferences.Snapshot);
        AllowCleanup = review.Choices.Any(x => x.CanReleaseAfterUpdate && (!Snapshot || !x.Installations.Any()));
        RemoveByDefault = AllowCleanup && (pending?.Remove ?? preferences.RemoveOld);
        RetainByDefault = AllowRollback && (pending?.Retain ?? preferences.KeepRollback);
        _repeat = pending?.RepeatChoices ?? !preferences.AskForComponents;
        _pending = pending?.Id;
    }

    public BatchOptions Options(LoadoutId? profile, bool remove, bool retain) =>
        new(profile, AllowRollback && remove && retain, _repeat, Review.Rules, _pending);
}
