using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Diagnostics.Emitters;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Library.Installers;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NSubstitute;
using NexusId = NexusMods.Sdk.NexusModsApi.NexusModsGameId;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewSavedProfileGuardTests
{
    private sealed class Manifest : IGameManifest
    {
        public static int ApiVersion => 1;
        public static void Register(IServiceCollection services) => services.AddGameIntegration<Preview>();
    }

    // No real game, directory locator or optional manifest is needed by these tests.
    private sealed class Preview : IGame, IGameData<Preview>
    {
        internal const uint AppId = 4123456790;
        private Preview() { }

        public static GameId GameId { get; } = GameId.From("Synthetic.FormerInstallation");
        public static string DisplayName => "Synthetic preview";
        public static Optional<NexusId> NexusModsGameId => NexusId.From(55434);
        public static StoreIdentifiers RegisteredStores { get; } = new(GameId) { SteamAppIds = [AppId] };
        public static GamePreview ReadOnlyPreview { get; } = new(GameId, DisplayName,
            Substitute.For<IStreamFactory>(), Substitute.For<IStreamFactory>());

        public StoreIdentifiers StoreIdentifiers => RegisteredStores;
        public IStreamFactory IconImage => ReadOnlyPreview.IconImage;
        public IStreamFactory TileImage => ReadOnlyPreview.TileImage;
        public ImmutableDictionary<LocationId, AbsolutePath> GetLocations(IFileSystem fileSystem, GameLocatorResult gameLocatorResult)
            => throw new NotSupportedException();
        public GamePath GetPrimaryFile(GameInstallation installation) => throw new NotSupportedException();
        public ILibraryItemInstaller[] LibraryItemInstallers => [];
        public IDiagnosticEmitter[] DiagnosticEmitters => [];
        public ILoadoutSynchronizer Synchronizer => throw new NotSupportedException();
        public ISortOrderManager SortOrderManager => throw new NotSupportedException();
    }

    private sealed class Installer : ILibraryItemInstaller
    {
        internal int Attempts;

        public bool IsSupportedLibraryItem(LibraryItem.ReadOnly libraryItem)
        {
            Attempts++;
            return true;
        }

        public ValueTask<InstallerResult> ExecuteAsync(LibraryItem.ReadOnly libraryItem, LoadoutItemGroup.New loadoutGroup,
            ITransaction transaction, Loadout.ReadOnly loadout, CancellationToken cancellationToken)
        {
            Attempts++;
            return ValueTask.FromResult<InstallerResult>(new Success());
        }
    }

    [Theory]
    [InlineData("Copy")]
    [InlineData("Save")]
    [InlineData("Restore")]
    [InlineData("Delete")]
    [InlineData("DeleteWithoutDeactivation")]
    [InlineData("DeleteCheckpoint")]
    [InlineData("Import")]
    [InlineData("ExplicitInstaller")]
    [InlineData("Wrapper")]
    public async Task ExistingProfileCannotMutateAfterItsGameBecomesPreviewOnly(string operation)
    {
        using var sandbox = new NmaFixture();
        await using var services = Startup.AddTestServices(new ServiceCollection().AddLogging(),
                $"NMA2-Former-{Guid.NewGuid():N}", inMemory: true, GameStore.ManuallyAdded)
            .AddGameManifest<Manifest>()
            .BuildServiceProvider();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var connection = services.GetRequiredService<IConnection>();
        var profiles = new ProfileActions(services);
        var source = Path.Combine(sandbox.Root.FullName, "fixture.zip");
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
        {
            using var contents = zip.CreateEntry("mod.txt").Open();
            contents.Write("content"u8);
        }

        var archive = await services.GetRequiredService<ILibraryService>()
            .AddLocalFile(services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(source));
        Assert.False(archive.TargetGame.HasValue);
        var digest = SHA256.HashData(File.ReadAllBytes(source));
        var report = new ReviewReport(ArchiveReview.Protocol, [new ArchiveSummary(1, 7, Convert.ToHexString(digest), [])],
            new ReviewTotals(0, 0, 0, 0), []);
        Assert.True(report.CanImport);
        var regular = await manager.CreateLoadout(NmaFixture.Game(services), "Stored fixture");
        var point = await manager.CopyLoadout(regular.LoadoutId, asCheckpoint: true);
        Assert.Equal(regular.InstallationId, point.InstallationId);

        // Persist only the foreign metadata. No runtime game, locator or synchronizer exists for this ID.
        using (var change = connection.BeginTransaction())
        {
            change.Add(regular.InstallationId, GameInstallMetadata.GameId, Preview.NexusModsGameId.Value);
            await change.Commit();
        }

        var before = connection.Db;
        var inactive = Loadout.Load(before, regular.Id);
        Assert.True(inactive.IsValid());
        Assert.Equal(Preview.NexusModsGameId.Value, inactive.Installation.GameId);
        Assert.False(services.GetRequiredService<IGameRegistry>().TryGetGameInstallation(inactive, out _));
        Assert.Equal(LoadoutKind.Default, inactive.LoadoutKind);
        Assert.Equal(LoadoutKind.Checkpoint, Loadout.Load(before, point.Id).LoadoutKind);
        var hash = Assert.Single(LibraryArchive.Load(before, archive.Id).Children).AsLibraryFile().Hash;
        var store = services.GetRequiredService<IFileStore>();
        Assert.Equal("content"u8.ToArray(), await store.Load(hash, token: default));
        var explicitInstaller = new Installer();
        var callback = false;
        var target = regular.LoadoutId;

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            switch (operation)
            {
                case "Copy":
                    await manager.CopyLoadout(target);
                    break;
                case "Save":
                    await profiles.SaveAsync(target, "another", default);
                    break;
                case "Restore":
                    await profiles.RestoreAsync(point.LoadoutId, "restore", default);
                    break;
                case "Delete":
                    await manager.DeleteLoadout(target);
                    break;
                case "DeleteWithoutDeactivation":
                    await manager.DeleteLoadout(target, deactivateIfActive: false);
                    break;
                case "DeleteCheckpoint":
                    await profiles.DeleteCheckpointAsync(point.LoadoutId);
                    break;
                case "Import":
                    await profiles.ImportAsync(target, "draft", [source], report, new Progress<int>(), default);
                    break;
                case "ExplicitInstaller":
                    await manager.InstallItem(LibraryItem.Load(before, archive.Id), target, installer: explicitInstaller);
                    break;
                case "Wrapper":
                    await manager.InstallItemWrapper(target, _ =>
                    {
                        callback = true;
                        throw new NotSupportedException("Callback must not run");
                    });
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(operation));
            }
        });

        Assert.False(callback);
        Assert.Equal(0, explicitInstaller.Attempts);
        var after = connection.Db;
        Assert.Equal(before.BasisTxId, after.BasisTxId);
        Assert.Equal(LoadoutKind.Default, Loadout.Load(after, regular.Id).LoadoutKind);
        Assert.Equal(LoadoutKind.Checkpoint, Loadout.Load(after, point.Id).LoadoutKind);
        Assert.Equal(archive.Id, Assert.Single(LocalFile.All(after)).Id);
        Assert.Equal("content"u8.ToArray(), await store.Load(hash, token: default));
        Assert.Equal(digest, SHA256.HashData(File.ReadAllBytes(source)));
    }
}
