using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Rules;
using NexusMods.Backend;
using NexusMods.CrossPlatform;
using NexusMods.Games.Generic;
using NexusMods.Games.RedEngine;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Games.TestFramework;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;

namespace NexusMods.DataModel.Tests;

public sealed class ApplyResolutionTests(ITestOutputHelper helper)
    : AIsolatedGameTest<ApplyResolutionTests, Cyberpunk2077Game>(helper)
{
    protected override IServiceCollection AddServices(IServiceCollection services)
        => base.AddServices(services)
            .AddOSInterop()
            .AddRuntimeDependencies()
            .AddGenericGameSupport()
            .AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.61"), stores: [GameStore.ManuallyAdded])
            .AddRedEngineGames();

    private AbsolutePath Root => GameInstallation.Locations[LocationId.Game].Path;
    private static GamePath Key(string name) => new(LocationId.Game, name);

    private static SyncNode Existing(byte[] data) => new()
    {
        Actions = Actions.DeleteFromDisk,
        Disk = new SyncNodePart { Hash = Xx3Hasher.Hash(data), Size = Size.From((ulong)data.Length), LastModifiedTicks = 0 },
    };

    private async Task<(Loadout.ReadOnly Profile, string Journal)> InterruptAsync(bool mixed)
    {
        Assert.IsType<UniversalStubbedGameLocator<Cyberpunk2077Game>>(GameInstallation.LocatorResult.Locator);
        Assert.Contains("NexusMods.Games.TestFramework-", Root.ToString());
        Root.CreateDirectory();
        await Root.Combine("game.txt").WriteAllBytesAsync("original"u8.ToArray());
        await Root.Combine("keep.txt").WriteAllTextAsync("unchanged");
        if (mixed) await Root.Combine("remove.txt").WriteAllBytesAsync("removed"u8.ToArray());
        var profile = await CreateLoadout();
        await Synchronizer.Synchronize(profile);
        profile = profile.Rebase();
        var tree = new Dictionary<GamePath, SyncNode> { [Key("game.txt")] = Existing("original"u8.ToArray()) };
        var data = new Dictionary<GamePath, byte[]> { [Key("game.txt")] = "modified"u8.ToArray() };
        if (mixed)
        {
            tree[Key("remove.txt")] = Existing("removed"u8.ToArray());
            tree[Key("new.txt")] = new SyncNode();
            data[Key("new.txt")] = "added"u8.ToArray();
        }
        using var apply = new ApplyFiles(GameInstallation, Logger);
        apply.Bind(profile.Installation);
        await apply.PublishAsync(tree, data, FileStore, profile.Id.ToString(), profile.Db.BasisTxId.ToString(), null);
        return (profile, apply.JournalPath);
    }

    [Fact]
    public async Task RollbackRestoresReplacedAndDeletedFilesAndRemovesOnlyTheNewFile()
    {
        var (profile, journal) = await InterruptAsync(mixed: true);
        var basis = Connection.Db.BasisTxId;
        Assert.False(Root.Combine("remove.txt").FileExists);
        Assert.Equal("added", await Root.Combine("new.txt").ReadAllTextAsync());
        var review = await ApplyRecoveryPlan.InspectAsync(profile);
        Assert.NotNull(review);
        Assert.False(review.Committed);
        Assert.Equal(3, review.Files);
        Assert.Equal(3, review.Replacements);
        Assert.Equal("modified", await Root.Combine("game.txt").ReadAllTextAsync());
        Assert.Equal(review, await ApplyRecoveryPlan.InspectAsync(profile));
        await review.ResolveAsync(profile);
        Assert.Equal("original", await Root.Combine("game.txt").ReadAllTextAsync());
        Assert.Equal("removed", await Root.Combine("remove.txt").ReadAllTextAsync());
        Assert.False(Root.Combine("new.txt").FileExists);
        Assert.Equal("unchanged", await Root.Combine("keep.txt").ReadAllTextAsync());
        Assert.False(File.Exists(journal));
        Assert.Null(await ApplyRecoveryPlan.InspectAsync(profile));
        Assert.Null(await ApplyRecoveryPlan.InspectAsync(profile));
        Assert.Equal(basis, Connection.Db.BasisTxId);
        Assert.DoesNotContain(Root.EnumerateFiles(), f => f.FileName.ToString().StartsWith(".nma2-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SecondInterruptionDoesNotReplayTheAlreadyRestoredFile()
    {
        var (profile, journal) = await InterruptAsync(mixed: true);
        using var record = JsonDocument.Parse(await File.ReadAllBytesAsync(journal));
        var file = record.RootElement.GetProperty("Files")[0];
        File.Replace(file.GetProperty("Previous").GetString()!, file.GetProperty("Target").GetString()!,
            file.GetProperty("Staged").GetString()!);
        Assert.Equal("original", await Root.Combine("game.txt").ReadAllTextAsync());
        var review = await ApplyRecoveryPlan.InspectAsync(profile);
        Assert.NotNull(review);
        Assert.Equal(2, review.Replacements);
        await review.ResolveAsync(profile);
        Assert.Equal("original", await Root.Combine("game.txt").ReadAllTextAsync());
        Assert.Equal("removed", await Root.Combine("remove.txt").ReadAllTextAsync());
        Assert.False(Root.Combine("new.txt").FileExists);
        Assert.Null(await ApplyRecoveryPlan.InspectAsync(profile));
    }

    [Fact]
    public async Task NewEditInvalidatesTheEntireReviewBeforeTheFirstWrite()
    {
        var (profile, journal) = await InterruptAsync(mixed: true);
        var review = await ApplyRecoveryPlan.InspectAsync(profile);
        Assert.NotNull(review);
        var stale = review with { Operation = Guid.NewGuid() };
        await Assert.ThrowsAsync<IOException>(() => stale.ResolveAsync(profile));
        await Root.Combine("new.txt").WriteAllTextAsync("manual edit");
        await Assert.ThrowsAsync<IOException>(() => review.ResolveAsync(profile));
        Assert.Equal("modified", await Root.Combine("game.txt").ReadAllTextAsync());
        Assert.Equal("manual edit", await Root.Combine("new.txt").ReadAllTextAsync());
        Assert.False(Root.Combine("remove.txt").FileExists);
        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(journal));
        var previous = document.RootElement.GetProperty("Files")[0].GetProperty("Previous").GetString()!;
        Assert.Equal("original", await File.ReadAllTextAsync(previous));
        Assert.True(ALoadoutSynchronizer.HasInterruptedApply(GameInstallation));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("truncated")]
    [InlineData("digest")]
    public async Task InvalidRecordsBlockRecoveryAndReindex(string damage)
    {
        var (profile, journal) = await InterruptAsync(mixed: false);
        if (damage == "missing") File.Delete(journal);
        if (damage == "truncated") await File.WriteAllTextAsync(journal, "{");
        if (damage == "digest") await File.WriteAllBytesAsync(journal + ".sha256", new byte[32]);
        Assert.True(ALoadoutSynchronizer.HasInterruptedApply(GameInstallation));
        await Assert.ThrowsAsync<IOException>(() => ApplyRecoveryPlan.InspectAsync(profile));
        await Assert.ThrowsAsync<IOException>(() => Synchronizer.ReindexState(GameInstallation));
        Assert.Equal("modified", await Root.Combine("game.txt").ReadAllTextAsync());
        var backup = Assert.Single(Root.EnumerateFiles(), f => f.FileName.ToString().EndsWith(".bak", StringComparison.Ordinal));
        Assert.Equal("original", await backup.ReadAllTextAsync());
    }

    [Fact]
    public async Task DatabaseCommitBeforePhaseChangeAllowsOnlyCleanup()
    {
        var (profile, journal) = await InterruptAsync(mixed: false);
        var metadata = profile.Installation;
        var disk = DiskStateEntry.FindByGame(metadata.Db, metadata).Single(e => (GamePath)e.Path == Key("game.txt"));
        using (var tx = Connection.BeginTransaction())
        {
            tx.Add(disk.Id, DiskStateEntry.Hash, Xx3Hasher.Hash("modified"u8.ToArray()));
            tx.Add(metadata.Id, GameInstallMetadata.LastSyncedLoadout, profile.Id);
            tx.Add(metadata.Id, GameInstallMetadata.LastSyncedLoadoutTransaction, EntityId.From(tx.ThisTxId.Value));
            tx.Add(metadata.Id, GameInstallMetadata.LastScannedDiskStateTransaction, EntityId.From(tx.ThisTxId.Value));
            await tx.Commit();
        }
        var basis = Connection.Db.BasisTxId;
        var review = await ApplyRecoveryPlan.InspectAsync(profile);
        Assert.NotNull(review);
        Assert.True(review.Committed);
        Assert.Equal(0, review.Replacements);
        await review.ResolveAsync(profile);
        Assert.Equal("modified", await Root.Combine("game.txt").ReadAllTextAsync());
        Assert.Equal(basis, Connection.Db.BasisTxId);
        Assert.False(File.Exists(journal));
        Assert.Null(await ApplyRecoveryPlan.InspectAsync(profile));
    }
}
