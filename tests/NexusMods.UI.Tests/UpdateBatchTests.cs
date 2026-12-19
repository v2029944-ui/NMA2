using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Features.Updates;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

// This fixture counts all checkpoints before and after a transaction. Other tests
// use the same in-memory connection, so they must not write into it concurrently.
[CollectionDefinition("NMA2 batch database", DisableParallelization = true)]
public sealed class BatchDatabaseCollection;

[Collection("NMA2 batch database")]
public sealed class UpdateBatchTests(IServiceProvider services)
{
    private readonly IConnection _db = services.GetRequiredService<IConnection>();
    private readonly ILoadoutManager _manager = services.GetRequiredService<ILoadoutManager>();
    private readonly VersionCatalog _catalog = new(services);

    private async Task<LoadoutId> Profile(string label)
    {
        var game = services.GetRequiredService<IGameRegistry>().LocateGameInstallations()
            .Single(x => x.LocatorResult.Locator is UniversalStubbedGameLocator<Cyberpunk2077Game>);
        return (await _manager.CreateLoadout(game, label)).LoadoutId;
    }

    private async Task<LoadoutItemGroup.ReadOnly> Install(ModRelease release, LoadoutId profile)
        => (await _manager.InstallItem(LibraryItem.Load(_db.Db, release.Id), profile)).LoadoutItemGroup!.Value;

    private LoadoutItem.ReadOnly[] Links(ModRelease release) =>
        LibraryLinkedLoadoutItem.FindByLibraryItem(_db.Db, release.Id).Select(x => x.AsLoadoutItem()).ToArray();

    [Theory]
    [InlineData(true, false, 3)]
    [InlineData(true, true, 0)]
    [InlineData(false, false, 0)]
    public async Task TwoModsThreeOldVersionsTwoProfiles(bool clean, bool checkpoints, int removed)
    {
        var dir = Directory.CreateTempSubdirectory("NMA2-batch-");
        try
        {
            var suffix = (clean ? "A" : "B") + (checkpoints ? "C" : "D");
            var primary = await Profile("Ночь " + suffix);
            var other = await Profile("Утро " + suffix);
            var empty = await Profile("Без модов " + suffix);
            string Archive(string mod, string version) =>
                VersionCatalogTests.Archive(dir, mod + suffix, version, mod + suffix);
            var files = new[] { Archive("Night", "1.0"), Archive("Night", "1.1"), Archive("Night", "1.2"),
                Archive("Sky", "2.5"), Archive("Sky", "2.7"), Archive("Night RU", "4.0") };
            var items = await _catalog.AddArchivesAsync(files, default);
            var disabled = await Install(items[0], primary);
            var enabled = await Install(items[1], other);
            await Install(items[3], primary);
            await Install(items[3], other);
            using (var tx = _db.BeginTransaction())
            {
                tx.Add(disabled.Id, LoadoutItem.Disabled, Null.Instance);
                await tx.Commit();
            }
            var oldPriority = LoadoutItemGroupPriority.FindByTarget(_db.Db, disabled.Id).Single().Priority;
            var before = Loadout.All(_db.Db).Select(x => x.Id).ToHashSet();
            var choices = (await _catalog.ReadAsync(primary, default)).Where(x => items.Any(i => i.Id == x.File.Id)).ToArray();
            var first = choices.Single(c => c.File.Id == items[0].Id);
            var secondMod = choices.Single(c => c.File.Id == items[3].Id);
            VersionCatalog.Plan([first], choices).Select(c => c.File.Id).Should()
                .BeEquivalentTo([items[0].Id, items[1].Id]);
            var sameTarget = choices.Where(c => c.Target == first.Target && c.HasUpdate).ToArray();
        sameTarget.Should().HaveCount(2);
        VersionCatalog.InstalledTargets(sameTarget).Should().ContainSingle();
        VersionCatalog.Plan(sameTarget, choices).Should().BeEquivalentTo(VersionCatalog.Plan([first], choices));
        VersionCatalog.InstalledTargets(choices).Should().HaveCount(2);
        var plan = VersionCatalog.Plan([first, first, secondMod], choices);
            plan.Should().HaveCount(3);
            var result = await _catalog.UpdateBatchAsync(plan, clean, checkpoints, default);
            result.Profiles.Should().Be(2);
            result.Targets.Should().Be(2);
            result.Installations.Should().Be(4);
            result.Removed.Should().Be(removed);
            result.CleanupFailed.Should().BeFalse();
            var night = Links(items[2]);
            night.Select(x => x.LoadoutId).Should().BeEquivalentTo([primary, other]);
            var a = night.Single(x => x.LoadoutId == primary);
            a.Contains(LoadoutItem.Disabled).Should().BeTrue();
            a.ParentId.Should().Be(disabled.AsLoadoutItem().ParentId);
            LoadoutItemGroupPriority.FindByTarget(_db.Db, a.Id).Single().Priority.Should().Be(oldPriority);
            var b = night.Single(x => x.LoadoutId == other);
            b.Contains(LoadoutItem.Disabled).Should().BeFalse();
            b.ParentId.Should().Be(enabled.AsLoadoutItem().ParentId);
            Links(items[4]).Select(x => x.LoadoutId).Should().BeEquivalentTo([primary, other]);
            Links(items[5]).Should().BeEmpty();
            Links(items[2]).Should().NotContain(x => x.LoadoutId == empty);
            foreach (var index in new[] { 0, 1, 3 })
            {
                LibraryItem.Load(_db.Db, items[index].Id).IsValid().Should().Be(removed == 0);
                Links(items[index]).Where(x => x.Loadout.LoadoutKind != LoadoutKind.Checkpoint).Should().BeEmpty();
                File.Exists(files[index]).Should().BeTrue();
            }
            var newProfiles = Loadout.All(_db.Db).Where(x => !before.Contains(x.Id)).ToArray();
            newProfiles.Should().HaveCount(checkpoints ? 2 : 0);
            if (checkpoints)
            {
                newProfiles.Should().OnlyContain(x => x.LoadoutKind == LoadoutKind.Checkpoint);
                Links(items[0]).Should().ContainSingle().Which.Contains(LoadoutItem.Disabled).Should().BeTrue();
                Links(items[1]).Should().ContainSingle().Which.Contains(LoadoutItem.Disabled).Should().BeFalse();
                Links(items[3]).Select(x => x.LoadoutId).Should().BeEquivalentTo(newProfiles.Select(x => x.LoadoutId));
                (await _catalog.RemoveOldAsync(plan, default)).Should().Be(0);
            }
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task InvalidSecondProfileDiscardsStagedFirstInstallAndBothSnapshots()
    {
        var dir = Directory.CreateTempSubdirectory("NMA2-abort-");
        try
        {
            var a = await Profile("First");
            var b = await Profile("Second");
            var items = await _catalog.AddArchivesAsync(new[] { "1.1", "1.4", "1.5" }
                .Select(v => VersionCatalogTests.Archive(dir, "Failure", v, "failure")).ToArray(), default);
            var ga = await Install(items[0], a);
            var gb = await Install(items[0], b);
            var before = Loadout.All(_db.Db).Select(x => x.Id).ToHashSet();
            // The second source deliberately no longer matches the installed group.
            var work = new LoadoutReplacement[]
            {
                new(a, ga.LoadoutItemGroupId, items[0].Id, items[1].Id),
                new(b, gb.LoadoutItemGroupId, items[2].Id, items[1].Id),
            };
            Func<Task> run = () => _manager.ReplaceBatch(work, true).AsTask();
            await run.Should().ThrowAsync<InvalidOperationException>();
            Links(items[0]).Select(x => x.Id).Should().BeEquivalentTo([ga.Id, gb.Id]);
            Links(items[1]).Should().BeEmpty();
            Loadout.All(_db.Db).Select(x => x.Id).Should().BeEquivalentTo(before);
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task NewlyInstalledProfileInvalidatesOldConfirmationWithoutDeletingAnything()
    {
        var dir = Directory.CreateTempSubdirectory("NMA2-stale-");
        try
        {
            var a = await Profile("Main");
            var b = await Profile("Late");
            var items = await _catalog.AddArchivesAsync([
                VersionCatalogTests.Archive(dir, "Sunlit City", "3.1", "sun"),
                VersionCatalogTests.Archive(dir, "Sunlit City", "3.2", "sun")], default);
            await Install(items[0], a);
            var old = (await _catalog.ReadAsync(a, default)).Single(c => c.File.Id == items[0].Id);
            await Install(items[0], b);
            Func<Task> update = () => _catalog.UpdateBatchAsync([old], true, true, default);
            await update.Should().ThrowAsync<InvalidOperationException>();
            Links(items[0]).Select(x => x.LoadoutId).Should().BeEquivalentTo([a, b]);
            Links(items[1]).Should().BeEmpty();
            LibraryItem.Load(_db.Db, items[0].Id).IsValid().Should().BeTrue();
        }
        finally { dir.Delete(recursive: true); }
    }
}
