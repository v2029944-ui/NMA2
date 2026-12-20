using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Features.Updates.Tests;

public sealed class CompanionReachabilityTests
{
    private static ModChoice Update(ulong id, ulong destination)
    {
        var use = new ModUse(LoadoutId.From(EntityId.From(1)), default, "Profile", LoadoutKind.Default,
            false, default, EntityId.From(id));
        ModRelease Archive(ulong key, string version, ModUse[] sites) =>
            new(LibraryItemId.From(EntityId.From(key)), "archive.zip", 32, DateTimeOffset.UnixEpoch,
                new ModDetails($"Mod {id}", "group", version), sites, false, null, null);

        return new ModChoice(Archive(id, "1.0", [use]), Archive(destination, "2.0", []), null);
    }

    private static ModRelation Rule(ulong source, ulong target, FollowRule mode) =>
        new(Guid.NewGuid(), source, target, $"Mod {source}", $"Mod {target}", RelationKind.Companion, mode, "");

    [Fact]
    public void HeldPeerCannotSelectOtherFilesSharingItsDestination()
    {
        var root = Update(1, 10);
        ModChoice[] catalog = [root, Update(2, 20), Update(3, 20), Update(4, 40)];
        ModRelation[] rules = [Rule(1, 2, FollowRule.Together), Rule(2, 99, FollowRule.Wait), Rule(3, 4, FollowRule.Together)];

        var preview = VersionCatalog.Review([root], catalog, rules);

        Assert.Equal(root, Assert.Single(preview.Choices));
        Assert.Contains($"Mod 1 + Mod 2 · {UiText.RHeld}", preview.Notes);
        Assert.Contains($"Mod 2 + Mod 99 · {UiText.RHeld}", preview.Notes);
        Assert.DoesNotContain($"Mod 3 + Mod 4 · {UiText.RJoined}", preview.Notes);
        Assert.Equal(rules, preview.Rules);
    }

    [Fact]
    public void AnotherReachablePeerCanStillSelectItsOwnSiblings()
    {
        var root = Update(1, 10);
        ModChoice[] catalog = [root, Update(2, 20), Update(3, 20), Update(4, 20)];
        ModRelation[] rules = [Rule(1, 2, FollowRule.Together), Rule(2, 99, FollowRule.Wait), Rule(1, 4, FollowRule.Together)];

        var preview = VersionCatalog.Review([root], catalog, rules);

        Assert.Equal(new ulong[] { 1, 4, 3 }, preview.Choices.Select(choice => choice.File.Key));
        Assert.Contains($"Mod 1 + Mod 4 · {UiText.RJoined}", preview.Notes);
        Assert.Contains($"Mod 1 + Mod 2 · {UiText.RHeld}", preview.Notes);
    }

    [Fact]
    public void RemovedCompanionDoesNotLeaveNotificationsForAnUnrelatedFile()
    {
        var held = Update(1, 10);
        var retained = Update(4, 40);
        ModChoice[] catalog = [held, Update(2, 20), Update(3, 30), retained];
        ModRelation[] rules = [Rule(1, 99, FollowRule.Wait), Rule(1, 2, FollowRule.Together),
            Rule(2, 3, FollowRule.Notify), Rule(4, 3, FollowRule.Notify)];

        var preview = VersionCatalog.Review([held, retained], catalog, rules);

        Assert.Equal(retained, Assert.Single(preview.Choices));
        Assert.Contains($"Mod 1 + Mod 99 · {UiText.RHeld}", preview.Notes);
        Assert.Contains($"Mod 4 + Mod 3 · {UiText.RNotify}", preview.Notes);
        Assert.DoesNotContain($"Mod 2 + Mod 3 · {UiText.RNotify}", preview.Notes);
    }
}
