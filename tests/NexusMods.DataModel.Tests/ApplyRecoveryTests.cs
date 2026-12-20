using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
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
using NexusMods.Sdk.Settings;
using NexusMods.StandardGameLocators.TestHelpers;
using Xunit.Abstractions;

namespace NexusMods.DataModel.Tests;

public sealed class ApplyRecoveryTests(ITestOutputHelper helper)
    : AIsolatedGameTest<ApplyRecoveryTests, Cyberpunk2077Game>(helper)
{
    protected override IServiceCollection AddServices(IServiceCollection services)
        => base.AddServices(services)
            .AddOSInterop()
            .AddRuntimeDependencies()
            .AddGenericGameSupport()
            .AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.61"), stores: [GameStore.ManuallyAdded])
            .AddRedEngineGames();

    [Fact]
    public void SpaceIsCheckedPerVolumeAndIncludesAllStagingFiles()
    {
        const long available = (1 << 20) + 8192;
        ApplyFiles.CheckSpace([("a", 1), ("b", 4096)], _ => available);
        Assert.Throws<IOException>(() => ApplyFiles.CheckSpace([("a", 1), ("a", 1)], _ => available));
        Assert.Throws<IOException>(() => ApplyFiles.CheckSpace([("a", 1), ("b", 1)],
            drive => drive == "a" ? long.MaxValue : available - 1));
        Assert.Throws<IOException>(() => ApplyFiles.CheckSpace([("a", 1)], _ => -1));
        Assert.Throws<OverflowException>(() => ApplyFiles.CheckSpace([("a", ulong.MaxValue)], _ => long.MaxValue));
    }

    [Fact]
    public async Task ExclusiveLeasePreventsAnotherApplyOrReindex()
    {
        using (var first = new ApplyFiles(GameInstallation, Logger))
        {
            Assert.Throws<IOException>(() => new ApplyFiles(GameInstallation, Logger));
            await Assert.ThrowsAsync<IOException>(() => Synchronizer.ReindexState(GameInstallation));
            Assert.False(File.Exists(first.JournalPath));
        }
        using var reopened = new ApplyFiles(GameInstallation, Logger);
        Assert.False(File.Exists(reopened.JournalPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UncommittedFilesBlockReindexAndPreservePreimages(bool truncateJournal)
    {
        var folder = GameInstallation.Locations[LocationId.Game].Path;
        Assert.Contains("NexusMods.Games.TestFramework-", folder.ToString());
        var relative = new GamePath(LocationId.Game, "original.txt");
        var file = folder.Combine("original.txt");
        var before = "original"u8.ToArray();
        var after = "replacement"u8.ToArray();
        folder.CreateDirectory();
        await file.WriteAllBytesAsync(before);
        var node = new SyncNode
        {
            Disk = new SyncNodePart { Hash = Xx3Hasher.Hash(before), Size = Size.From((ulong)before.Length), LastModifiedTicks = 0 },
            Actions = Actions.DeleteFromDisk,
        };
        string journal;
        using (var batch = new ApplyFiles(GameInstallation, Logger))
        {
            journal = batch.JournalPath;
            await batch.PublishAsync(new() { [relative] = node }, new() { [relative] = after }, FileStore, "profile", "base", null);
            // Simulate losing the process after the rename but before the DB commit.
        }
        try
        {
            using var record = JsonDocument.Parse(await File.ReadAllBytesAsync(journal));
            var entry = record.RootElement.GetProperty("Files").EnumerateArray().Single();
            var backup = entry.GetProperty("Previous").GetString()!;
            Assert.Equal(Path.GetFullPath(file.GetFullPath()), Path.GetFullPath(entry.GetProperty("Target").GetString()!));
            Assert.Equal(before, await File.ReadAllBytesAsync(backup));
            Assert.Equal(after, await File.ReadAllBytesAsync(file.GetFullPath()));
            if (truncateJournal) await File.WriteAllTextAsync(journal, "{");
            await file.WriteAllTextAsync("external change");
            // The first access creates the game's default settings asynchronously.
            _ = Synchronizer;
            await ServiceProvider.GetRequiredService<ISettingsManager>().FlushAsync();
            var basis = Connection.Db.BasisTxId;
            await Assert.ThrowsAsync<IOException>(() => Synchronizer.ReindexState(GameInstallation));
            Assert.Throws<IOException>(() => new ApplyFiles(GameInstallation, Logger));
            Assert.Equal(basis, Connection.Db.BasisTxId);
            Assert.Equal("external change", await file.ReadAllTextAsync());
            Assert.Equal(before, await File.ReadAllBytesAsync(backup));
            Assert.True(File.Exists(journal));
        }
        finally
        {
            File.Delete(journal);
        }
    }
}
