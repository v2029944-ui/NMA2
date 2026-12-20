using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Games.FileHashes;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Localization;
using NexusMods.StandardGameLocators.TestHelpers;

namespace NexusMods.UI.Tests;

public sealed partial class GameIndexTests
{
    private static ALoadoutSynchronizer Synchronizer(GameInstallation game) =>
        Assert.IsAssignableFrom<ALoadoutSynchronizer>(game.GetGame().Synchronizer);

    [Fact]
    public async Task InitialScanIncludesPreexistingModsWithoutClaimingTheyAreStoreFiles()
    {
        await using var services = Open();
        var game = NmaFixture.Game(services);
        var root = game.Locations[LocationId.Game].Path;
        await (root / "game.dat").WriteAllBytesAsync("original"u8.ToArray());
        await (root / "manual.dat").WriteAllBytesAsync("thirdparty"u8.ToArray());
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Test");
        await manager.DeactivateCurrentLoadout(game);
        var db = services.GetRequiredService<IConnection>();
        var before = db.Db;
        var sync = Synchronizer(game);
        var first = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
        Assert.Equal(GameIndexStatus.ManifestUnavailable, first.Status);
        Assert.Equal(2, first.Files.Count);
        Assert.All(first.Files, row => Assert.Equal(GameIndexOrigin.Local, row.Origin));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sync.ConfirmGameIndexAsync(first, default));
        var hashes = Assert.IsType<IndexHashes>(services.GetRequiredService<IFileHashesService>());
        hashes.Files = [ManifestFile("game.dat", "original")];
        var partial = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
        Assert.Equal(GameIndexStatus.UnverifiedFiles, partial.Status);
        Assert.Equal(GameIndexOrigin.Manifest, partial.Files.Single(row => row.Path == hashes.Files[0].Path).Origin);
        Assert.Equal(GameIndexOrigin.Local, partial.Files.Single(row => row.Path != hashes.Files[0].Path).Origin);
        Assert.Same(before, db.Db);
        Assert.Equal("thirdparty", await (root / "manual.dat").ReadAllTextAsync());
    }

    [Fact]
    public async Task StoreRepairReindexesConfirmedBytesAndAWithdrawnManifestFallsBackToLocalEvidence()
    {
        await using var services = Open();
        var game = NmaFixture.Game(services);
        var root = game.Locations[LocationId.Game].Path;
        var original = root / "game.dat";
        await original.WriteAllBytesAsync("original"u8.ToArray());
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(game, "Test");
        await manager.DeactivateCurrentLoadout(game);
        var sync = Synchronizer(game);
        var hashes = Assert.IsType<IndexHashes>(services.GetRequiredService<IFileHashesService>());
        hashes.Files = [ManifestFile("game.dat", "repaired"), ManifestFile("new.dat", "patch")];
        hashes.Version = "2.0";
        var locator = Assert.IsType<UniversalStubbedGameLocator<Cyberpunk2077Game>>(game.LocatorResult.Locator);
        locator.LocatorIds = [LocatorId.From("3976631896")];
        await original.WriteAllBytesAsync("repaired"u8.ToArray());
        await (root / "new.dat").WriteAllBytesAsync("patch"u8.ToArray());
        var preview = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
        Assert.Equal(GameIndexStatus.Ready, preview.Status);
        Assert.Equal("1.0", preview.RecordedVersion.Value);
        Assert.Equal("2.0", preview.DetectedVersion.Value);
        Assert.Equal("3976631895", Assert.Single(preview.RecordedIds).Value);
        Assert.Equal("3976631896", Assert.Single(preview.DetectedIds).Value);
        Assert.Contains(preview.Files, row => row.Change == GameIndexChange.Added);
        Assert.Contains(preview.Files, row => row.Change == GameIndexChange.Changed);
        Assert.All(preview.Files, row => Assert.Equal(GameIndexOrigin.Manifest, row.Origin));
        await sync.ConfirmGameIndexAsync(preview, default);

        var again = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
        Assert.Equal("2.0", again.RecordedVersion.Value);
        Assert.Equal("3976631896", Assert.Single(again.RecordedIds).Value);
        Assert.All(again.Files, row => Assert.Equal(GameIndexChange.Unchanged, row.Change));
        hashes.Files = [];
        var local = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
        Assert.Equal(GameIndexStatus.ManifestUnavailable, local.Status);
        Assert.All(local.Files, row => Assert.Equal(GameIndexOrigin.Local, row.Origin));
        Assert.Equal("repaired", await original.ReadAllTextAsync());
        Assert.Equal("patch", await (root / "new.dat").ReadAllTextAsync());
    }

    [Fact]
    public async Task ActiveOverrideReplacedAfterReviewIsDetectedEvenWithSameLengthAndTimestamp()
    {
        await using var services = Open();
        var game = NmaFixture.Game(services);
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        var manifest = ManifestFile("active.dat", "original");
        var hashes = Assert.IsType<IndexHashes>(services.GetRequiredService<IFileHashesService>());
        hashes.Files = [manifest];
        var file = game.Locations.ToAbsolutePath(manifest.Path);
        await file.WriteAllBytesAsync("override"u8.ToArray());
        var sync = Synchronizer(game);
        await sync.Synchronize(profile.Rebase());
        var db = services.GetRequiredService<IConnection>();
        var before = db.Db;
        var review = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
        Assert.Equal(GameIndexStatus.ActiveProfile, review.Status);
        var entry = Assert.Single(review.Files);
        Assert.True(entry.ProfileOwned);
        Assert.Equal(GameIndexOrigin.Unknown, entry.Origin);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sync.ConfirmGameIndexAsync(review, default));
        var stamp = File.GetLastWriteTimeUtc(file.GetFullPath());
        await file.WriteAllBytesAsync("external"u8.ToArray());
        File.SetLastWriteTimeUtc(file.GetFullPath(), stamp);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(file.GetFullPath()));
        var error = await Assert.ThrowsAsync<IOException>(() => sync.ConfirmGameIndexAsync(review, default));
        Assert.Equal(UiText.GameReviewIndexStale, error.Message);
        Assert.Same(before, db.Db);
        Assert.Equal("external", await file.ReadAllTextAsync());
    }

    [Fact]
    public async Task NewVersionOrManifestOrMissingFileInvalidatesThePreviousApproval()
    {
        await using var services = Open();
        var game = NmaFixture.Game(services);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var old = game.Locations[LocationId.Game].Path / "old.dat";
        await old.WriteAllBytesAsync("old"u8.ToArray());
        var profile = await manager.CreateLoadout(game, "Test");
        await manager.DeactivateCurrentLoadout(game);
        var sync = Synchronizer(game);
        var hashes = Assert.IsType<IndexHashes>(services.GetRequiredService<IFileHashesService>());
        hashes.Files = [ManifestFile("old.dat", "old")];
        var before = profile.Rebase().Db;
        var approved = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
        Assert.Equal(GameIndexStatus.Ready, approved.Status);
        hashes.Version = "2.0";
        await Assert.ThrowsAsync<IOException>(() => sync.ConfirmGameIndexAsync(approved, default));
        hashes.Version = "1.0";
        hashes.Files = [ManifestFile("old.dat", "new")];
        await Assert.ThrowsAsync<IOException>(() => sync.ConfirmGameIndexAsync(approved, default));
        hashes.Files = [ManifestFile("old.dat", "old"), ManifestFile("old.dat", "new")];
        await Assert.ThrowsAsync<IOException>(() => sync.PreviewGameIndexAsync(profile.LoadoutId, default));
        hashes.Files = [ManifestFile("old.dat", "old")];
        old.Delete();
        await Assert.ThrowsAsync<IOException>(() => sync.ConfirmGameIndexAsync(approved, default));
        var missing = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
        Assert.Equal(GameIndexStatus.UnverifiedFiles, missing.Status);
        Assert.Equal(GameIndexChange.Removed, Assert.Single(missing.Files).Change);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sync.PreviewGameIndexAsync(profile.LoadoutId, new CancellationToken(true)));
        Assert.Same(before, profile.Rebase().Db);
        Assert.False(old.FileExists);
    }

    [Fact]
    public async Task ChangedInstallationPathBlocksReuseOfTheIndex()
    {
        await using var services = Open();
        var game = NmaFixture.Game(services);
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Test");
        var sync = Synchronizer(game);
        var preview = await sync.PreviewGameIndexAsync(profile.LoadoutId, default);
        var db = services.GetRequiredService<IConnection>();
        using (var tx = db.BeginTransaction())
        {
            tx.Add(profile.InstallationId, GameInstallMetadata.Path, profile.Installation.Path + "-moved");
            await tx.Commit();
        }
        var before = db.Db;
        var error = await Assert.ThrowsAsync<IOException>(() => sync.ConfirmGameIndexAsync(preview, default));
        Assert.Equal(UiText.GameReviewIndexMoved, error.Message);
        Assert.Same(before, db.Db);
    }
}
