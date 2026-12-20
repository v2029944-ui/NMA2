using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Features.Updates.Tests;

public sealed class CompanionReviewTests
{
    private static ModChoice Choice(ulong id, ulong? target = null, bool pinned = false, bool locked = false)
    {
        var use = new ModUse(LoadoutId.From(EntityId.From(1)), default, "Profile", LoadoutKind.Default,
            locked, default, EntityId.From(id));
        ModRelease Release(ulong key, string version, ModUse[] uses) =>
            new(LibraryItemId.From(EntityId.From(key)), "file.zip", 10, DateTimeOffset.UnixEpoch,
                new ModDetails($"File {id}", "group", version), uses, false, null, null);

        return new ModChoice(Release(id, "1.0", [use]) with { Pinned = pinned },
            Release(10_000 + (target ?? id), "2.0", []), null);
    }

    private static ModRelation Link(ulong from, ulong to, FollowRule mode = FollowRule.Together) =>
        new(Guid.NewGuid(), from, to, $"File {from}", $"File {to}", RelationKind.Companion, mode, "");

    [Fact]
    public void NamedPeerPrecedesOtherInstalledFilesForTheSameTarget()
    {
        var one = Choice(1);
        ModChoice[] rows = [one, Choice(2, 8), Choice(3, 8), Choice(4), Choice(5, 8, pinned: true), Choice(6, 8, locked: true)];
        ModRelation[] rules = [Link(1, 3), Link(1, 4), Link(2, 4)];
        var preview = VersionCatalog.Review([one], rows, rules);

        Assert.Equal(new ulong[] { 1, 3, 2, 4 }, preview.Choices.Select(c => c.File.Key));
        Assert.Equal(new[]
        {
            $"File 1 + File 3 · {UiText.RJoined}",
            $"File 1 + File 4 · {UiText.RJoined}",
            $"File 2 + File 4 · {UiText.RJoined}",
        }, preview.Notes);
        Assert.Equal(rules, preview.Rules);
    }

    [Fact]
    public void HeldRootDropsItsExclusiveCompanionAndPreservesFirstPassSiblingOrder()
    {
        var held = Choice(1);
        var valid = Choice(2);
        ModChoice[] rows = [held, valid, Choice(3, 8), Choice(4, 8), Choice(5, 8), Choice(6)];
        ModRelation[] rules = [Link(1, 5), Link(1, 6), Link(1, 99, FollowRule.Wait), Link(2, 4)];
        var preview = VersionCatalog.Review([held, valid], rows, rules);

        Assert.Equal(new ulong[] { 2, 4, 5, 3 }, preview.Choices.Select(c => c.File.Key));
        Assert.Contains($"File 1 + File 99 · {UiText.RHeld}", preview.Notes);
        Assert.DoesNotContain($"File 1 + File 6 · {UiText.RJoined}", preview.Notes);
    }

    [Fact]
    public void RecheckingACycleReleasesParentsOnlyWhenTheRequirementCanJoin()
    {
        var one = Choice(1);
        var two = Choice(2);
        ModRelation[] rules = [Link(1, 2, FollowRule.Wait), Link(2, 1, FollowRule.Wait), Link(2, 3, FollowRule.Wait)];
        var blocked = VersionCatalog.Review([one], [one, two, Choice(3, pinned: true)], rules);
        Assert.Empty(blocked.Choices);
        Assert.Contains($"File 2 + File 3 · {UiText.RHeld}", blocked.Notes);
        Assert.Contains($"File 1 · {UiText.RHeld}", blocked.Notes);

        var ready = VersionCatalog.Review([one], [one, two, Choice(3)], rules);
        Assert.Equal(new ulong[] { 1, 2, 3 }, ready.Choices.Select(c => c.File.Key));
        Assert.Equal(rules.Select(link => $"{link.PrimaryName} + {link.PartnerName} · {UiText.RJoined}"), ready.Notes);
    }

    [Fact]
    public void NotificationOrPinnedPeerCannotPullInOtherVariants()
    {
        var selected = Choice(1);
        ModChoice[] rows = [Choice(1, pinned: true), Choice(2, 8, pinned: true), Choice(3, 8), Choice(4, 8)];
        var preview = VersionCatalog.Review([selected, selected], rows, [Link(1, 2), Link(1, 3, FollowRule.Notify)]);
        Assert.Same(selected, Assert.Single(preview.Choices));
        Assert.Contains($"File 1 + File 3 · {UiText.RNotify}", preview.Notes);
    }

    [Fact]
    public void DeepCircularChainVisitsEachFileOnceInBreadthFirstOrder()
    {
        const int count = 240;
        var rows = Enumerable.Range(1, count).Select(id => Choice((ulong)id)).ToArray();
        var rules = Enumerable.Range(1, count).Select(id => Link((ulong)id, (ulong)(id % count + 1))).ToArray();
        var preview = VersionCatalog.Review([rows[0]], rows.Reverse(), rules);
        Assert.Equal(rows, preview.Choices);
        Assert.Equal(rules.Select(link => $"{link.PrimaryName} + {link.PartnerName} · {UiText.RJoined}"), preview.Notes);
    }
}
