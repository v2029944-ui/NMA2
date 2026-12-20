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
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Loadouts;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;

namespace NexusMods.DataModel.Tests;

public sealed class ApplyPreparationTests(ITestOutputHelper helper)
    : AIsolatedGameTest<ApplyPreparationTests, Cyberpunk2077Game>(helper)
{
    protected override IServiceCollection AddServices(IServiceCollection services)
        => base.AddServices(services)
            .AddOSInterop()
            .AddRuntimeDependencies()
            .AddGenericGameSupport()
            .AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.61"), stores: [GameStore.ManuallyAdded])
            .AddRedEngineGames();

    private AbsolutePath Root => GameInstallation.Locations[LocationId.Game].Path;

    private sealed record Interruption(Loadout.ReadOnly Profile, string Journal, string Stage, string Backup)
    {
        public string Preserved => Stage + ".incomplete";
    }

    private async Task<Interruption> InterruptAsync()
    {
        Assert.IsType<UniversalStubbedGameLocator<Cyberpunk2077Game>>(GameInstallation.LocatorResult.Locator);
        Assert.Contains("NexusMods.Games.TestFramework-", Root.ToString());
        Root.CreateDirectory();
        var original = "original"u8.ToArray();
        await Root.Combine("game.txt").WriteAllBytesAsync(original);
        var profile = await CreateLoadout();
        await Synchronizer.Synchronize(profile);
        profile = profile.Rebase();
        var key = new GamePath(LocationId.Game, "game.txt");
        var node = new SyncNode
        {
            Actions = Actions.DeleteFromDisk | Actions.ExtractToDisk,
            Disk = new SyncNodePart { Hash = Xx3Hasher.Hash(original), Size = Size.From((ulong)original.Length), LastModifiedTicks = 0 },
            Loadout = new SyncNodePart { Hash = Xx3Hasher.Hash("replacement"u8.ToArray()), Size = Size.From(11UL), LastModifiedTicks = 0 },
        };

        // The store has no replacement. Snapshot the real sealed journal before the
        // normal exception cleanup, then replay the disk state of a lost process.
        string journal;
        byte[] plan;
        byte[] seal;
        using (var batch = new ApplyFiles(GameInstallation, Logger))
        {
            batch.Bind(profile.Installation);
            journal = batch.JournalPath;
            var failure = await Record.ExceptionAsync(() => batch.PublishAsync(new() { [key] = node }, new(),
                FileStore, profile.Id.ToString(), profile.Db.BasisTxId.ToString(), null));
            Assert.NotNull(failure);
            plan = await File.ReadAllBytesAsync(journal);
            seal = await File.ReadAllBytesAsync(journal + ".sha256");
        }
        using var record = JsonDocument.Parse(plan);
        Assert.Equal("Preparing", record.RootElement.GetProperty("Phase").GetString());
        var file = record.RootElement.GetProperty("Files").EnumerateArray().Single();
        var stage = file.GetProperty("Staged").GetString()!;
        var backup = file.GetProperty("Previous").GetString()!;
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        await File.WriteAllBytesAsync(journal, plan);
        await File.WriteAllBytesAsync(journal + ".sha256", seal);
        await File.WriteAllTextAsync(stage, "repl");
        return new Interruption(profile, journal, stage, backup);
    }

    [Fact]
    public async Task ConfirmedPreparationPreservesPartialBytesAndLeavesTheOriginalIntact()
    {
        var stop = await InterruptAsync();
        var basis = Connection.Db.BasisTxId;
        var review = await ApplyRecoveryPlan.InspectAsync(stop.Profile);
        Assert.NotNull(review);
        Assert.False(review.Committed);
        Assert.Equal(0, review.Replacements);
        Assert.Contains(".incomplete", review.Examples);
        Assert.Equal(review, await ApplyRecoveryPlan.InspectAsync(stop.Profile));
        Assert.Equal("repl", await File.ReadAllTextAsync(stop.Stage));
        Assert.False(File.Exists(stop.Preserved));
        Assert.True(File.Exists(stop.Journal));
        await review.ResolveAsync(stop.Profile);
        Assert.Equal("original", await Root.Combine("game.txt").ReadAllTextAsync());
        Assert.Equal("repl", await File.ReadAllTextAsync(stop.Preserved));
        Assert.False(File.Exists(stop.Stage));
        Assert.False(File.Exists(stop.Backup));
        Assert.False(File.Exists(stop.Journal));
        Assert.Equal(basis, Connection.Db.BasisTxId);
        Assert.Null(await ApplyRecoveryPlan.InspectAsync(stop.Profile));
    }

    [Fact]
    public async Task SameLengthEditToTheFragmentInvalidatesConfirmation()
    {
        var stop = await InterruptAsync();
        var review = await ApplyRecoveryPlan.InspectAsync(stop.Profile);
        Assert.NotNull(review);
        await File.WriteAllTextAsync(stop.Stage, "edit");
        await Assert.ThrowsAsync<IOException>(() => review.ResolveAsync(stop.Profile));
        Assert.Equal("edit", await File.ReadAllTextAsync(stop.Stage));
        Assert.Equal("original", await Root.Combine("game.txt").ReadAllTextAsync());
        Assert.False(File.Exists(stop.Preserved));
        Assert.True(File.Exists(stop.Journal));
    }

    [Fact]
    public async Task UnexpectedBackupOrChangedOriginalBlocksPreparationCleanup()
    {
        var stop = await InterruptAsync();
        await File.WriteAllTextAsync(stop.Backup, "original");
        await Assert.ThrowsAsync<IOException>(() => ApplyRecoveryPlan.InspectAsync(stop.Profile));
        Assert.Equal("original", await File.ReadAllTextAsync(stop.Backup));
        File.Delete(stop.Backup);
        await Root.Combine("game.txt").WriteAllTextAsync("edited");
        await Assert.ThrowsAsync<IOException>(() => ApplyRecoveryPlan.InspectAsync(stop.Profile));
        Assert.Equal("edited", await Root.Combine("game.txt").ReadAllTextAsync());
        Assert.Equal("repl", await File.ReadAllTextAsync(stop.Stage));
        Assert.True(File.Exists(stop.Journal));
    }

    [Fact]
    public async Task SecondInterruptionDoesNotOverwriteAnEarlierFragment()
    {
        var stop = await InterruptAsync();
        File.Move(stop.Stage, stop.Preserved);
        await File.WriteAllTextAsync(stop.Stage, "re");
        await Assert.ThrowsAsync<IOException>(() => ApplyRecoveryPlan.InspectAsync(stop.Profile));
        Assert.Equal("re", await File.ReadAllTextAsync(stop.Stage));
        Assert.Equal("repl", await File.ReadAllTextAsync(stop.Preserved));
        File.Delete(stop.Stage);
        var review = await ApplyRecoveryPlan.InspectAsync(stop.Profile);
        Assert.NotNull(review);
        await review.ResolveAsync(stop.Profile);
        Assert.Equal("original", await Root.Combine("game.txt").ReadAllTextAsync());
        Assert.Equal("repl", await File.ReadAllTextAsync(stop.Preserved));
        Assert.False(File.Exists(stop.Journal));
    }
}
