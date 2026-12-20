using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.App.UI.Pages.Sorting;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Paths;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ReadOnlyConflictTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FilesWithoutAPriorityRemainVisibleOnBothSidesOfAConflict(bool localOverride)
    {
        using var fixture = new NmaFixture();
        await using var services = CollectionRepeatTests.ServicesFor(fixture);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Приоритеты");
        var connection = services.GetRequiredService<IConnection>();
        async Task<(EntityId Group, EntityId Leaf, LoadoutItemGroupPriority.ReadOnly Priority)> Add(string title)
        {
            var archive = VersionCatalogTests.Archive(fixture.Root, title, "1.0");
            var entry = await services.GetRequiredService<ILibraryService>()
                .AddLocalFile(services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(archive));
            var installation = await manager.InstallItem(LibraryItem.Load(connection.Db, entry.Id), profile.LoadoutId);
            var group = installation.LoadoutItemGroup!.Value;
            var file = Assert.Single(group.Children);
            var priority = Assert.Single(LoadoutItemGroupPriority.FindByTarget(connection.Db, group.Id));
            return (group.Id, file.Id, priority);
        }

        var ranked = await Add("Sun");
        var fixedFile = await Add("Cloud");
        using var tx = connection.BeginTransaction();
        tx.Delete(fixedFile.Priority.Id, recursive: false);
        if (localOverride) tx.Add(fixedFile.Group, LoadoutOverridesGroup.OverridesFor, profile.LoadoutId);
        await tx.Commit();

        var db = connection.Db;
        var editable = Assert.IsType<FileConflictParticipant>(FileConflictParticipant.Read(db, ranked.Leaf, unranked: false));
        var viewOnly = Assert.IsType<FileConflictParticipant>(FileConflictParticipant.Read(db, fixedFile.Leaf, unranked: true));
        Assert.Null(FileConflictParticipant.Read(db, fixedFile.Leaf, unranked: false));
        Assert.Null(viewOnly.PriorityId);
        Assert.Equal(0UL, viewOnly.Rank);
        Assert.Equal(localOverride, viewOnly.IsOverride);
        Assert.Equal(fixedFile.Group, viewOnly.GroupId);
        Assert.Equal(LoadoutItem.Load(db, fixedFile.Group).Name, viewOnly.Name);
        Assert.Equal(editable.Path, viewOnly.Path);

        var pair = localOverride
            ? new FileConflictsTreeDataGridAdapter.Conflict(viewOnly, editable)
            : new FileConflictsTreeDataGridAdapter.Conflict(editable, viewOnly);
        var message = new FileConflictsTreeDataGridAdapter.ViewConflictsMessage(ranked.Priority.LoadoutItemGroupPriorityId, [pair]);
        var details = FileConflictsViewModel.DescribeConflicts(db, message);
        Assert.Contains(viewOnly.Name, details);
        Assert.Contains(editable.Name, details);
        Assert.Contains("lights.archive", details, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(localOverride ? UiText.ReviewUiProfileOverride : UiText.ReviewUiRankReadOnly, details);
        Assert.True(details.IndexOf(pair.Winner.Name, StringComparison.Ordinal) < details.IndexOf(pair.Loser.Name, StringComparison.Ordinal));
        Assert.Empty(LoadoutItemGroupPriority.FindByTarget(connection.Db, fixedFile.Group));
    }
}
