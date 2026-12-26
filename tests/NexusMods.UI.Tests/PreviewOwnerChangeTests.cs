using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.GC;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewOwnerChangeTests
{
    [Fact]
    public async Task AParentFromAnotherProfileIsRejectedBeforeInstallerSelection()
    {
        await using var lab = new PreviewActionFixture();
        var regular = await lab.Manager.CreateLoadout(lab.Game, "regular");
        var previous = await lab.Manager.CreateLoadout(lab.Game, "previous");
        var source = await lab.Archive("previous");
        var parent = await lab.Install(previous.LoadoutId, source);
        var candidate = await lab.Archive("candidate");
        var retired = await lab.Retire(previous.LoadoutId);
        var db = lab.Connection.Db;
        Assert.Equal(retired.Id, parent.AsLoadoutItem().LoadoutId.Value);
        Assert.NotEqual(regular.Id, retired.Id);
        var installer = Substitute.For<ILibraryItemInstaller>();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await lab.Manager.InstallItem(LibraryItem.Load(db, candidate.Id), regular.LoadoutId,
                parent: parent.LoadoutItemGroupId, installer: installer));
        Assert.Equal(UiText.GameChangesUnavailable, error.Message);
        Assert.Empty(installer.ReceivedCalls());
        Assert.Equal(db.BasisTxId, lab.Connection.Db.BasisTxId);
        Assert.Empty(LibraryLinkedLoadoutItem.FindByLibraryItem(lab.Connection.Db, candidate.Id));
        var link = Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(lab.Connection.Db, source.Id));
        Assert.Equal(previous.LoadoutId, link.AsLoadoutItem().LoadoutId);
    }

    [Fact]
    public async Task InstallationChangedInsideTheInstallerRejectsTheOuterTransaction()
    {
        await using var lab = new PreviewActionFixture();
        var target = await lab.Manager.CreateLoadout(lab.Game, "ownership");
        var before = LoadoutItem.FindByLoadout(lab.Connection.Db, target.Id).Select(item => item.Id).ToArray();
        Assert.NotEmpty(before);
        IDb? changed = null;
        var error = await Record.ExceptionAsync(async () => await lab.Manager.InstallItemWrapper(target.LoadoutId, async tx =>
        {
            _ = new LoadoutItemGroup.New(tx, out var id)
            {
                IsGroup = true,
                LoadoutItem = new LoadoutItem.New(tx, id) { LoadoutId = target.LoadoutId, Name = "must not commit" },
            };
            changed = (await lab.Retire(target.LoadoutId)).Db;
            return LoadoutItemGroupId.From(id.Value);
        }));
        Assert.NotNull(changed);
        Assert.NotNull(error);
        Assert.Equal(UiText.GameChangesUnavailable, Assert.IsType<InvalidOperationException>(error.GetBaseException()).Message);
        var current = lab.Connection.Db;
        Assert.Equal(changed.BasisTxId, current.BasisTxId);
        Assert.Equal(PreviewActionFixture.ProtectedNexusId, Loadout.Load(current, target.Id).Installation.GameId);
        Assert.Equal(before, LoadoutItem.FindByLoadout(current, target.Id).Select(item => item.Id));
    }

    [Fact]
    public async Task MissingModuleAfterRestartPreservesTheProfileAndItsArchive()
    {
        using var lab = new NmaFixture();
        LoadoutId profile;
        EntityId archive;
        await using (var provider = lab.Open())
        {
            var connection = provider.GetRequiredService<IConnection>();
            var regular = await provider.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(provider), "stored");
            var source = VersionCatalogTests.Archive(lab.Root, "stored", "1.0", "stored");
            var file = await provider.GetRequiredService<ILibraryService>()
                .AddLocalFile(provider.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(source));
            profile = regular.LoadoutId;
            archive = file.Id;
            using var tx = connection.BeginTransaction();
            tx.Add(regular.InstallationId, GameInstallMetadata.GameId, PreviewActionFixture.ProtectedNexusId);
            tx.Add(archive, LocalFile.TargetGame, PreviewActionFixture.ProtectedGame);
            await tx.Commit();
        }

        await using var reopened = lab.Open();
        Assert.DoesNotContain(reopened.GetServices<GamePreview>(), x => x.GameId == PreviewActionFixture.ProtectedGame);
        Assert.DoesNotContain(reopened.GetServices<IGameData>(), x => x.GameId == PreviewActionFixture.ProtectedGame);
        var profiles = reopened.GetRequiredService<ILoadoutManager>();
        var library = reopened.GetRequiredService<ILibraryService>();
        var catalog = VersionCatalog.For(reopened);
        var db = reopened.GetRequiredService<IConnection>();
        var current = db.Db;
        Assert.True(Loadout.Load(current, profile).IsValid());
        Assert.True(LocalFile.Load(current, archive).IsValid());
        var release = Assert.Single(await catalog.ReadAsync(null, default), row => row.File.Id.Value == archive);
        Assert.True(release.File.IsReadOnly);
        Assert.False(release.HasUpdate);
        Assert.False(release.CanClean);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await profiles.CopyLoadout(profile));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await library.RemoveLibraryItems([LibraryItem.Load(current, archive)], GarbageCollectorRunMode.DoNotRun));
        Assert.Equal(current.BasisTxId, db.Db.BasisTxId);
        Assert.Equal(LoadoutKind.Default, Loadout.Load(db.Db, profile).LoadoutKind);
        Assert.Equal(PreviewActionFixture.ProtectedGame, LocalFile.Load(db.Db, archive).TargetGame.Value);
    }
}
