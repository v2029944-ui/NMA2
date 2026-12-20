using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.Features.Updates;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.NexusModsApi;
using NexusMods.UI.Tests.Framework;
using R3;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ArchiveSnapshotTests(AvaloniaApp app)
{
    public enum Origin { Bundled, Nexus }

    [Theory]
    [InlineData(Origin.Nexus)]
    [InlineData(Origin.Bundled)]
    public async Task ReadersDoNotShowEmptyBeforeOtherProvidersReturn(Origin origin)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var game = NmaFixture.Game(services);
        var connection = services.GetRequiredService<IConnection>();
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Archive snapshots");
        var filter = new LibraryFilter(profile.LoadoutId, game.Game);

        if (origin == Origin.Bundled)
        {
            using var tx = connection.BeginTransaction();
            _ = new ManuallyCreatedArchive.New(tx, out var id)
            {
                Source = ManuallyCreatedArchive.CreationSource.CollectionBundled,
                LibraryArchive = new LibraryArchive.New(tx, id)
                {
                    IsArchive = true,
                    LibraryFile = new LibraryFile.New(tx, id)
                    {
                        Hash = Hash.Zero,
                        Size = NexusMods.Paths.Size.Zero,
                        FileName = "Bundle.zip",
                        LibraryItem = new LibraryItem.New(tx, id) { Name = "Bundle" },
                    },
                },
            };
            await tx.Commit();
        }
        else
        {
            var path = VersionCatalogTests.Archive(fixture.Root, "Bridge", "1.0", "bridge");
            using var tx = connection.BeginTransaction();
            var gameId = NexusModsGameId.From(3333);
            var page = new NexusModsModPageMetadata.New(tx)
            {
                Name = "Bridge",
                Uid = new ModUid(ModId.From(97231), gameId),
                GameDomain = GameDomain.From("cyberpunk2077"),
                UpdatedAt = DateTimeOffset.UtcNow,
                DataUpdatedAt = DateTimeOffset.UtcNow,
            };
            var file = new NexusModsFileMetadata.New(tx)
            {
                Uid = new FileUid(FileId.From(972310), gameId),
                ModPageId = page.Id,
                Name = "Bridge",
                Version = "1.0",
                UploadedAt = DateTimeOffset.FromUnixTimeSeconds(1751245300),
                Size = NexusMods.Paths.Size.FromLong(new FileInfo(path).Length),
            };
            var expected = (await tx.Commit()).Remap(file);
            var target = Path.Combine(fixture.Root.FullName, "Bridge-97231-1-0-1751245300.zip");
            File.Move(path, target);
            Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([target], default, expected: expected));
        }

        await WindowHost.OnUi(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var first = new LibraryTreeDataGridAdapter(services, filter);
            using var second = new LibraryTreeDataGridAdapter(services, filter);
            var empty = new List<bool>();
            using var initial = first.ShowEmptyState.Subscribe(empty.Add);
            using var later = second.ShowEmptyState.Subscribe(empty.Add);
            using var active = first.Activate();
            while (first.SourceCount.Value == 0) await Task.Delay(10, timeout.Token);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            using var other = second.Activate();
            while (second.SourceCount.Value == 0) await Task.Delay(10, timeout.Token);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

            Assert.DoesNotContain(true, empty);
            Assert.True(first.HasSnapshot.Value);
            Assert.True(second.HasSnapshot.Value);
            Assert.Equal(1, first.SourceCount.Value);
            Assert.Equal(1, second.SourceCount.Value);
        });
    }
}
