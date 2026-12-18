using NexusMods.App.UI.Workbench;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates.Tests;

public class BatchPlanTests
{
    private static ModUse Use(ulong profile, ulong parent, bool locked = false) =>
        new(LoadoutId.From(EntityId.From(profile)), default, "Profile", LoadoutKind.Default, locked, default, EntityId.From(parent));

    private static ModRelease Release(ulong id, params ModUse[] uses) =>
        new(LibraryItemId.From(EntityId.From(id)), "a.zip", 10, DateTimeOffset.UnixEpoch,
            new ModDetails("A", "a", id.ToString()), uses, false, null, null);

    [Fact]
    public void RequirementsAreIncludedInScopeButDoNotBecomeExplicitRequests()
    {
        var main = new ModChoice(Release(1, Use(1, 10), Use(1, 20)), Release(2), null);
        var dependency = new ModChoice(Release(3, Use(2, 10)), Release(4), null);
        var plan = new BatchPlan(new BatchReview([main, dependency], [], []), [main], new UpdatePreferences(), null);
        Assert.Equal(main.File.Id, Assert.Single(plan.Requested));
        Assert.Equal(2, plan.Profiles.Length);
        Assert.Equal(2, plan.Targets);
        Assert.False(plan.HasConflict);
        Assert.True(plan.AllowCleanup);
        Assert.True(plan.AllowRollback);
        Assert.True(plan.RemoveByDefault);
        Assert.False(plan.RetainByDefault);
        Assert.False(plan.Options(null, false, true).Retain);
        Assert.True(plan.Options(null, true, true).Retain);
    }

    [Fact]
    public void ConflictingReplacementsAreDetectedWithinTheSameProfileAndParent()
    {
        var next = Release(3);
        var first = new ModChoice(Release(1, Use(1, 10)), next, null);
        var other = new ModChoice(Release(2, Use(1, 10)), next, null);
        var plan = new BatchPlan(new BatchReview([first, other], [], []), [first, other], new UpdatePreferences(), null);
        Assert.True(plan.HasConflict);
        Assert.Equal(1, plan.Targets);
        Assert.Single(plan.Profiles);
    }

    [Fact]
    public void SnapshotAndLockedCopiesCannotEnableDeletionOrRetention()
    {
        var next = Release(3);
        var mixed = new ModChoice(Release(1, Use(1, 10), Use(2, 22, locked: true)), next, null);
        var settings = new UpdatePreferences { KeepRollback = true };
        var locked = new BatchPlan(new BatchReview([mixed], [], []), [mixed], settings, null);
        Assert.False(locked.AllowCleanup);
        Assert.False(locked.RemoveByDefault);
        Assert.False(locked.Options(null, true, true).Retain);
        var choice = new ModChoice(Release(2, Use(1, 10)), next, null);
        var pending = new PendingBatch(Guid.NewGuid(), DateTimeOffset.UnixEpoch, null, null,
            [], Remove: true, Snapshot: true, Retain: true, RepeatChoices: false, Rules: []);
        var resumed = new BatchPlan(new BatchReview([choice], [], []), [choice], settings, pending);
        Assert.True(resumed.Snapshot);
        Assert.False(resumed.AllowCleanup);
        Assert.False(resumed.AllowRollback);
        Assert.False(resumed.RetainByDefault);
        var options = resumed.Options(null, true, true);
        Assert.False(options.Retain);
        Assert.False(options.RepeatChoices);
        Assert.Equal(pending.Id, options.Resume);
    }
}
