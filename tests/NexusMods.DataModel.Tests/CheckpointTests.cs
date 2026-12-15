using System.IO.Compression;
using FluentAssertions;
using NexusMods.App.UI.Workbench;
using NexusMods.StandardGameLocators.TestHelpers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Games.TestFramework;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;

namespace NexusMods.DataModel.Tests;

public class CheckpointTests(IServiceProvider provider) : AGameTest<Cyberpunk2077Game>(provider)
{
    [Fact]
    public async Task CheckpointRestoresHierarchyAndPrioritiesWithoutChangingTheSource()
    {
        var source = await CreateLoadout();
        using var tx = Connection.BeginTransaction();
        _ = new LoadoutItemGroup.New(tx, out var groupId)
        {
            IsGroup = true,
            LoadoutItem = new LoadoutItem.New(tx, groupId) { LoadoutId = source, Name = "Мод" }
        };
        _ = new LoadoutItem.New(tx)
        {
            LoadoutId = source, Name = "Данные мода", ParentId = groupId,
        };
        _ = new LoadoutItemGroupPriority.New(tx)
        {
            LoadoutId = source, TargetId = groupId, Priority = ConflictPriority.From(42),
        };
        tx.Add(source.Id, Loadout.LastAppliedDateTime, DateTimeOffset.UtcNow);
        var result = await tx.Commit();

        var checkpoint = await LoadoutManager.CopyLoadout(source.LoadoutId, suggestedName: "До обновления", asCheckpoint: true);
        checkpoint.Name.Should().Be("До обновления");
        checkpoint.IsVisible().Should().BeFalse();
        checkpoint.LastAppliedDateTime.Value.Should().Be(DateTimeOffset.MinValue);

        using var changed = Connection.BeginTransaction();
        changed.Add(result[groupId], LoadoutItem.Name, "Новое название");
        await changed.Commit();
        var restored = await LoadoutManager.CopyLoadout(checkpoint.LoadoutId, suggestedName: "Восстановлено");
        restored.IsVisible().Should().BeTrue();
        restored.Name.Should().Be("Восстановлено");
        restored.ShortName.Should().NotBe(source.ShortName);
        restored.LastAppliedDateTime.Value.Should().Be(DateTimeOffset.MinValue);
        var db = Connection.Db;
        var group = LoadoutItem.FindByLoadout(db, restored).Single(item => item.Name == "Мод");
        group.Id.Should().NotBe(result[groupId]);
        LoadoutItem.FindByLoadout(db, restored).Single(item => item.Name == "Данные мода").ParentId.Value.Should().Be(group.Id);
        var rule = LoadoutItemGroupPriority.FindByLoadout(db, restored).Single(x => x.TargetId.Value == group.Id);
        rule.Priority.Should().Be(ConflictPriority.From(42));
        LoadoutItem.Load(db, result[groupId]).Name.Should().Be("Новое название");
        Loadout.Load(db, source.Id).LastAppliedDateTime.Value.Should().NotBe(DateTimeOffset.MinValue);
        await LoadoutManager.DeleteLoadout(checkpoint.LoadoutId, deactivateIfActive: false);
        LoadoutItem.Load(Connection.Db, group.Id).Name.Should().Be("Мод");
    }

    [Fact]
    public async Task ImportThroughNativeCheckAndInstallerDoesNotDeployOrTouchOriginal()
    {
        GameInstallation.LocatorResult.Locator.Should().BeOfType<UniversalStubbedGameLocator<Cyberpunk2077Game>>();
        var source = await CreateLoadout();
        var originalCount = LoadoutItem.FindByLoadout(Connection.Db, source).Count();
        var actions = new ProfileActions(ServiceProvider);
        await using var folder = TemporaryFileManager.CreateFolder("Пример архива");
        var local = folder.Path.Combine("Ночной город.zip").ToString();
        const string relativePath = "archive/pc/mod/nma2_demo.archive";
        using (var archive = ZipFile.Open(local, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry(relativePath).Open());
            writer.Write("NMA2 integration fixture");
        }
        string[] paths = [local];
        var review = await ArchiveReview.ScanAsync(paths, CancellationToken.None);
        review.CanImport.Should().BeTrue();
        var id = await actions.ImportAsync(source.LoadoutId, "Только копия", paths, review, new Progress<int>(), CancellationToken.None);
        var db = Connection.Db;
        var imported = Loadout.Load(db, id);
        imported.Name.Should().Be("Только копия");
        imported.Id.Should().NotBe(source.Id);
        LoadoutItem.FindByLoadout(db, imported).Count().Should().BeGreaterThan(originalCount);
        LoadoutItem.FindByLoadout(db, source).Count().Should().Be(originalCount);
        GameInstallation.LocatorResult.Path.Combine(relativePath).FileExists.Should().BeFalse();
        actions.ReadProfiles().Should().Contain(p => p.Id == id && !p.IsCheckpoint);
        var snapshotId = await actions.SaveAsync(id, "До изменений", CancellationToken.None);
        var copyId = await actions.RestoreAsync(snapshotId, "После восстановления", CancellationToken.None);
        var restored = Loadout.Load(Connection.Db, copyId);
        LoadoutItem.FindByLoadout(Connection.Db, restored).Count().Should().Be(LoadoutItem.FindByLoadout(db, imported).Count());
        var deletingLiveProfile = () => actions.DeleteCheckpointAsync(copyId);
        await deletingLiveProfile.Should().ThrowAsync<InvalidOperationException>();
        await actions.DeleteCheckpointAsync(snapshotId);
        actions.ReadProfiles().Should().NotContain(p => p.Id == snapshotId);
    }

    [Fact]
    public async Task CompareSnapshotMatchesDuplicatesAndDetectsRenamesStateAndPriority()
    {
        var source = await CreateLoadout();
        var actions = new ProfileActions(ServiceProvider);
        using var tx = Connection.BeginTransaction();
        _ = new LoadoutItemGroup.New(tx, out var first)
        {
            IsGroup = true,
            LoadoutItem = new LoadoutItem.New(tx, first) { LoadoutId = source, Name = "Осень" }
        };
        _ = new LoadoutItemGroup.New(tx, out var second)
        {
            IsGroup = true,
            LoadoutItem = new LoadoutItem.New(tx, second) { LoadoutId = source, Name = "Осень" }
        };
        _ = new LoadoutItemGroup.New(tx, out var third)
        {
            IsGroup = true,
            LoadoutItem = new LoadoutItem.New(tx, third) { LoadoutId = source, Name = "Огни" }
        };
        var priority = new LoadoutItemGroupPriority.New(tx)
        {
            LoadoutId = source, TargetId = second, Priority = ConflictPriority.From(10),
        };
        var result = await tx.Commit();
        var point = await actions.SaveAsync(source.LoadoutId, "База", CancellationToken.None);
        ProfileComparison Compare() => actions.Compare(point, source.LoadoutId, CancellationToken.None);
        Compare().Changes.Should().Be(0);

        using var changes = Connection.BeginTransaction();
        changes.Add(result[second], LoadoutItem.Disabled, Null.Instance);
        changes.Add(result[priority.Id], LoadoutItemGroupPriority.Priority, ConflictPriority.From(5));
        changes.Add(result[third], LoadoutItem.Name, "Зима");
        await changes.Commit();

        var diff = Compare();
        diff.Comparable.Should().BeTrue();
        diff.SavedCount.Should().Be(3);
        diff.Changes.Should().Be(3);
        diff.Rows.Single(x => !x.Changed).Name.Should().Be("Осень");
        var changed = diff.Rows.Single(x => x.Changed && x.Name == "Осень");
        changed.Description.Should().Contain(UiText.PointPriorityChanged).And.Contain(UiText.PointDisabledLabel);
        diff.Rows.Single(x => x.Name == "Огни").Description.Should().Contain(UiText.PointSnapshotOnly);
        diff.Rows.Single(x => x.Name == "Зима").Description.Should().Contain(UiText.PointProfileOnly);
        var copy = await actions.RestoreAsync(point, "Из снимка", CancellationToken.None);
        actions.Compare(point, copy, CancellationToken.None).Changes.Should().Be(0);
        await actions.DeleteCheckpointAsync(point);
    }

    [Fact]
    public async Task CancelledCopyDoesNotLeaveAnEmptyProfile()
    {
        var source = await CreateLoadout();
        var count = Loadout.All(Connection.Db).Count();
        var copy = () => LoadoutManager.CopyLoadout(source.LoadoutId, new CancellationToken(true)).AsTask();
        await copy.Should().ThrowAsync<OperationCanceledException>();
        Loadout.All(Connection.Db).Count().Should().Be(count);
    }
}
