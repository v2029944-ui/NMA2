using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.App.UI;
using NexusMods.App.UI.Workbench;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Sdk.NexusModsApi;
using NexusMods.Sdk.Localization;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Networking.ModUpdates;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class UpdateHistoryTests(IServiceProvider services) : IDisposable
{
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("NMA2-history-");
    private readonly IConnection _conn = services.GetRequiredService<IConnection>();
    private readonly ILoadoutManager _manager = services.GetRequiredService<ILoadoutManager>();
    private readonly VersionCatalog _catalog = new(services);

    public void Dispose() => _temp.Delete(recursive: true);

    private async Task<LoadoutId> Profile(string name)
    {
        var game = services.GetRequiredService<IGameRegistry>().LocateGameInstallations()
            .Single(x => x.LocatorResult.Locator is UniversalStubbedGameLocator<Cyberpunk2077Game>);
        return (await _manager.CreateLoadout(game, name)).LoadoutId;
    }

    private Task<ModRelease[]> Versions(string name, params string[] versions) =>
        _catalog.AddArchivesAsync(versions.Select(v => VersionCatalogTests.Archive(_temp, name, v, name)).ToArray(), default);

    private async Task<LoadoutItemGroup.ReadOnly> Install(ModRelease release, LoadoutId profile) =>
        (await _manager.InstallItem(LibraryItem.Load(_conn.Db, release.Id), profile)).LoadoutItemGroup!.Value;

    private LoadoutItem.ReadOnly[] Uses(ModRelease release) =>
        LibraryLinkedLoadoutItem.FindByLibraryItem(_conn.Db, release.Id).Select(x => x.AsLoadoutItem()).ToArray();

    private Task<UpdateResult> Update(ModChoice[] plan, LoadoutId profile, bool retain = true, bool clean = true) =>
        _catalog.UpdateBatchAsync(plan, clean, false, default, options: new BatchOptions(profile, retain, true, _catalog.Relations()));

    [Fact]
    public async Task UndoReturnsExactInstallationsWithoutUndoingOtherEdits()
    {
        var a = await Profile("Откат 1");
        var b = await Profile("Откат 2");
        var versions = await Versions("Midnight", "1.0", "1.2", "1.5");
        var other = (await Versions("Sunrise", "2.5")).Single();
        var first = await Install(versions[0], a);
        await Install(versions[1], b);
        using (var tx = _conn.BeginTransaction())
        {
            tx.Add(first.Id, LoadoutItemGroup.InstallerChoices, "saved-settings");
            await tx.Commit();
        }
        var previousFiles = LoadoutItem.FindByParent(_conn.Db, first.Id).Select(x => x.Name).ToArray();
        previousFiles.Should().NotBeEmpty();
        var rows = await _catalog.ReadAsync(a, default);
        var plan = VersionCatalog.Plan(rows.Where(x => x.File.Id == versions[0].Id), rows);
        var result = await Update(plan, a);
        result.Reserved.Should().Be(2);
        var restarted = new VersionCatalog(services);
        var receipt = restarted.History().Single(x => x.Changes.Any(c => c.From == versions[0].Key));
        receipt.Profiles.Should().Be(2);
        receipt.RetainUntil.Should().NotBeNull();
        receipt.Changes.Should().HaveCount(2);
        restarted.CanUndo(receipt).Should().BeTrue();
        (await restarted.ReadAsync(a, default)).Should().NotContain(x => x.File.Id == versions[0].Id);
        foreach (var file in versions.Take(2)) LocalFile.Load(_conn.Db, file.Id).IsValid().Should().BeFalse();

        await Install(other, b);
        var updated = Uses(versions[2]).Single(i => i.LoadoutId == a);
        using (var tx = _conn.BeginTransaction())
        {
            tx.Add(updated.Id, LoadoutItem.Disabled, Null.Instance);
            await tx.Commit();
        }
        var priority = LoadoutItemGroupPriority.FindByTarget(_conn.Db, updated.Id).Single().Priority;
        await restarted.UndoAsync(receipt.Id, default);
        var restored = Uses(versions[0]).Single();
        restored.LoadoutId.Should().Be(a);
        restored.Contains(LoadoutItem.Disabled).Should().BeTrue();
        LoadoutItemGroup.Load(_conn.Db, restored.Id).InstallerChoices.Value.Should().Be("saved-settings");
        LoadoutItemGroupPriority.FindByTarget(_conn.Db, restored.Id).Single().Priority.Should().Be(priority);
        LoadoutItem.FindByParent(_conn.Db, restored.Id).Select(i => i.Name).Should().BeEquivalentTo(previousFiles);
        Uses(versions[1]).Single().LoadoutId.Should().Be(b);
        Uses(versions[2]).Should().BeEmpty();
        Uses(other).Single().LoadoutId.Should().Be(b);
        foreach (var file in versions) LocalFile.Load(_conn.Db, file.Id).IsValid().Should().BeTrue();
        restarted.History().Single(x => x.Id == receipt.Id).Undone.Should().NotBeNull();
        await FluentActions.Awaiting(() => restarted.UndoAsync(receipt.Id, default)).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task ExpirationOnlyRemovesReservedOlderFiles()
    {
        var profile = await Profile("Очистка резерва");
        var items = await Versions("Expiry", "1.0", "1.1");
        await Install(items[0], profile);
        var row = (await _catalog.ReadAsync(profile, default)).Single(c => c.File.Id == items[0].Id);
        await Update([row], profile);
        var record = _catalog.History().Single(x => x.Changes.Any(c => c.From == items[0].Key));
        await _catalog.PurgeExpiredAsync(DateTimeOffset.UtcNow.AddDays(6), default);
        _catalog.CanUndo(record).Should().BeTrue();
        await _catalog.PurgeExpiredAsync(DateTimeOffset.UtcNow.AddDays(8), default);
        _catalog.CanUndo(record).Should().BeFalse();
        LibraryItem.Load(_conn.Db, items[0].Id).IsValid().Should().BeFalse();
        Uses(items[1]).Should().ContainSingle();
        _temp.GetFiles().Length.Should().Be(2);
    }

    [Fact]
    public async Task PinnedCompanionHoldsParentAndStalePlansCannotBypassTheLock()
    {
        var p = await Profile("Русский");
        var mod = await Versions("Amber", "2.3", "2.5");
        var ru = await Versions("Amber RU", "2.3", "2.5");
        await Install(mod[0], p);
        await Install(ru[0], p);
        var link = await _catalog.RelateAsync(mod[0], ru[0], RelationKind.Translation, FollowRule.Wait);
        var rows = await _catalog.ReadAsync(p, default);
        var choice = rows.Single(x => x.File.Id == mod[0].Id);
        var review = VersionCatalog.Review([choice], rows, [link]);
        review.Choices.Should().HaveCount(2);
        await _catalog.PinAsync(ru[0], true);
        var blocked = await _catalog.ReadAsync(p, default);
        var pinned = blocked.Single(x => x.File.Id == ru[0].Id);
        pinned.HasUpdate.Should().BeFalse();
        VersionCatalog.Review([choice], blocked, [link]).Choices.Should().BeEmpty();
        await FluentActions.Awaiting(() => Update(review.Choices, p)).Should().ThrowAsync<InvalidOperationException>();
        await _catalog.PinAsync(pinned.File, false);
        await Update(review.Choices, p);
        var moved = _catalog.Relations().Single(x => x.Id == link.Id);
        moved.Primary.Should().Be(mod[1].Key);
        moved.Partner.Should().Be(ru[1].Key);
        var record = _catalog.History().Single(x => x.Changes.Any(c => c.From == mod[0].Key));
        await _catalog.UndoAsync(record.Id, default);
        _catalog.Relations().Should().Contain(link);
        Uses(ru[0]).Should().ContainSingle();
        await _catalog.UnlinkAsync(link);
        _catalog.Relations().Should().NotContain(link);
    }

    [Fact]
    public async Task CircularRequirementsAndMinimumVersionsNeverAddBlockedFiles()
    {
        var p = await Profile("Связи и зависимости");
        var a = await Versions("Rainfall", "3.0", "3.2");
        var b = await Versions("Rainfall RU", "2.0", "2.2");
        var c = await Versions("Framework", "2.7", "2.9");
        foreach (var mod in new[] { a[0], b[0], c[0] }) await Install(mod, p);
        var ab = await _catalog.RelateAsync(a[0], b[0], RelationKind.Translation, FollowRule.Wait);
        var ba = await _catalog.RelateAsync(b[0], a[0], RelationKind.Companion, FollowRule.Wait);
        var bc = await _catalog.RelateAsync(b[0], c[0], RelationKind.Dependency, FollowRule.Together, "2.10");
        var rows = await _catalog.ReadAsync(p, default);
        var root = rows.Single(r => r.File.Id == a[0].Id);
        var held = VersionCatalog.Review([root], rows, [ab, ba, bc]);
        held.Choices.Should().BeEmpty();
        held.Notes.Should().NotContain(n => n.Contains(UiText.RJoined));
        held.Notes.Should().Contain(n => n.Contains("2.10"));
        var canUpdate = VersionCatalog.Review([root], rows, [ab, ba, bc with { Minimum = "2.8" }]);
        canUpdate.Choices.Select(x => x.File.Id).Should().BeEquivalentTo([a[0].Id, b[0].Id, c[0].Id]);
        var notify = VersionCatalog.Review([root], rows, [ab with { Mode = FollowRule.Notify }, ba, bc]);
        notify.Choices.Should().ContainSingle(r => r.File.Key == a[0].Key);
        await FluentActions.Awaiting(() => _catalog.RelateAsync(a[0], c[0], RelationKind.Dependency, FollowRule.Wait, "unknown"))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task PausedTwoFileUpdateReusesFirstFileThenRestoresNexusRecords()
    {
        var p = await Profile("Прерванная очередь");
        var game = NexusModsGameId.From(3333);
        async Task<(ModRelease installed, string next)> Setup(uint page, string name)
        {
            string Prepare(string version, long date)
            {
                var zip = VersionCatalogTests.Archive(_temp, name, version, name);
                var path = Path.Combine(_temp.FullName, $"{name}-{page}-{version.Replace('.', '-')}-{date}.zip");
                File.Move(zip, path);
                return path;
            }
            var old = Prepare("1.0", 1751245300);
            var next = Prepare("1.1", 1751320000);
            using var tx = _conn.BeginTransaction();
            var mod = new NexusModsModPageMetadata.New(tx)
            {
                Name = name, Uid = new ModUid(ModId.From(page), game),
                GameDomain = GameDomain.From("cyberpunk2077"),
                UpdatedAt = DateTimeOffset.UtcNow, DataUpdatedAt = DateTimeOffset.UtcNow,
            };
            NexusModsFileMetadata.New FileMeta(string version, uint id, string path, long when) => new(tx)
            {
                Uid = new FileUid(FileId.From(id), game), ModPageId = mod.Id, Name = name, Version = version,
                UploadedAt = DateTimeOffset.FromUnixTimeSeconds(when),
                Size = NexusMods.Paths.Size.FromLong(new FileInfo(path).Length),
            };
            var initial = FileMeta("1.0", page * 10, old, 1751245300);
            FileMeta("1.1", page * 10 + 1, next, 1751320000);
            var saved = await tx.Commit();
            var installed = (await _catalog.AddArchivesAsync([old], default, expected: saved.Remap(initial))).Single();
            await Install(installed, p);
            return (installed, next);
        }
        var a = await Setup(94601, "Agate");
        var b = await Setup(94602, "Beryl");
        var rows = await _catalog.ReadAsync(p, default);
        var choices = new[] { a, b }.Select(pair => rows.Single(r => r.File.Id == pair.installed.Id)).ToArray();
        var options = new BatchOptions(p, true, true, _catalog.Relations());
        await FluentActions.Awaiting(() => _catalog.UpdateBatchAsync(choices, true, false, default, async (file, i, total, ct) =>
        {
            total.Should().Be(2);
            if (i == 2) throw new OperationCanceledException();
            return (await _catalog.AddArchivesAsync([a.next], ct, expected: file)).Single();
        }, options: options)).Should().ThrowAsync<OperationCanceledException>();
        var restarted = new VersionCatalog(services);
        var ticket = restarted.Pending().Single(q => q.Profile == p.Value.Value);
        restarted.ReadyCount(ticket).Should().Be(1);
        Uses(a.installed).Should().ContainSingle();
        Uses(b.installed).Should().ContainSingle();
        var retry = (await restarted.ReadAsync(p, default))
            .Where(r => r.File.Id == a.installed.Id || r.File.Id == b.installed.Id).Reverse().ToArray();
        await FluentActions.Awaiting(() => restarted.UpdateBatchAsync(retry, true, false, default,
                (_, _, count, _) =>
                {
                    count.Should().Be(1);
                    throw new OperationCanceledException();
                }, options: options)).Should().ThrowAsync<OperationCanceledException>();
        restarted.Pending().Single(q => q.Profile == p.Value.Value).Id.Should().Be(ticket.Id);
        var resumed = await restarted.ResumePlanAsync(ticket, default);
        var result = await restarted.UpdateBatchAsync(resumed, true, false, default, async (file, i, total, ct) =>
        {
            total.Should().Be(1);
            i.Should().Be(1);
            file.Name.Should().Be("Beryl");
            return (await restarted.AddArchivesAsync([b.next], ct, expected: file)).Single();
        }, options: options with { Resume = ticket.Id });
        result.Reserved.Should().Be(2);
        restarted.Pending().Should().NotContain(q => q.Id == ticket.Id);
        var receipt = restarted.History().Single(h => h.Changes.Any(c => c.From == a.installed.Key));
        var visible = await restarted.ReadAsync(p, default);
        foreach (var file in new[] { a.installed, b.installed })
        {
            visible.Should().NotContain(r => r.File.Id == file.Id);
            LibraryUserFilters.ShouldShow(LibraryItem.Load(_conn.Db, file.Id)).Should().BeFalse();
        }
        await restarted.UndoAsync(receipt.Id, default);
        foreach (var file in new[] { a.installed, b.installed })
        {
            LibraryUserFilters.ShouldShow(LibraryItem.Load(_conn.Db, file.Id)).Should().BeTrue();
            NexusModsLibraryItem.Load(_conn.Db, file.Id).FileMetadata.Id.Should().Be(file.MetadataId!.Value);
            Uses(file).Should().ContainSingle();
        }
    }

    [Fact]
    public async Task NewerUpdatePreventsStaleUndoUntilItIsReversed()
    {
        var p = await Profile("Цепочка");
        var mod = await Versions("Chain", "1.0", "1.1");
        await Install(mod[0], p);
        async Task<UpdateHistory> Advance(ModRelease from)
        {
            var row = (await _catalog.ReadAsync(p, default)).Single(c => c.File.Id == from.Id);
            await Update([row], p, clean: false);
            return _catalog.History().Single(x => x.Changes.Any(c => c.From == from.Key));
        }
        var first = await Advance(mod[0]);
        await Versions("Chain", "1.2");
        var second = await Advance(mod[1]);
        _catalog.CanUndo(first).Should().BeFalse();
        await FluentActions.Awaiting(() => _catalog.UndoAsync(first.Id, default)).Should().ThrowAsync<InvalidOperationException>();
        await _catalog.UndoAsync(second.Id, default);
        await _catalog.UndoAsync(first.Id, default);
        Uses(mod[0]).Should().ContainSingle();
    }

    [Theory]
    [InlineData("2.10", "2.9", true)]
    [InlineData("2.3-beta", "2.3", false)]
    [InlineData("2.3+flavour", "2.3.0", true)]
    [InlineData("nightly", "3", null)]
    public void NativeRequirementComparison(string version, string minimum, bool? expected)
        => UpdateMatcher.MeetsRequirement(version, minimum).Should().Be(expected);
}
