using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.Features.Updates;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.NexusModsApi;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class LibraryMenuTests(AvaloniaApp app)
{
    public enum Origin { Local, Bundled, Nexus }

    [Theory]
    [InlineData(Origin.Nexus)]
    [InlineData(Origin.Bundled)]
    [InlineData(Origin.Local)]
    public async Task OnlyNexusRowsNeedTheReactiveHideUpdatesCommand(Origin origin)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var game = NmaFixture.Game(services);
        var connection = services.GetRequiredService<IConnection>();
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(game, "Library actions");
        var filter = new LibraryFilter(profile.LoadoutId, game.Game);
        ILibraryDataProvider provider;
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
            provider = new ManuallyCreatedArchiveDataProvider(services);
        }
        else
        {
            var path = VersionCatalogTests.Archive(fixture.Root, "Bridge", "1.0", "bridge");
            NexusModsFileMetadata.ReadOnly? expected = null;
            if (origin == Origin.Nexus)
            {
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
                expected = (await tx.Commit()).Remap(file);
                var target = Path.Combine(fixture.Root.FullName, "Bridge-97231-1-0-1751245300.zip");
                File.Move(path, target);
                path = target;
            }
            Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([path], default, expected: expected));
            provider = origin == Origin.Nexus ? new NexusModsDataProvider(services) : new LocalFileDataProvider(services);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var rows = await provider.ObserveLibraryItems(filter).FirstAsync(changes => changes.Count > 0).ToTask(timeout.Token);
        using var parent = Assert.Single(rows).Current;
        var children = await parent.ChildrenObservable.FirstAsync(changes => changes.Count > 0).ToTask(timeout.Token);
        using var child = Assert.Single(children).Current;
        foreach (var row in new[] { parent, child })
        {
            var nexus = origin == Origin.Nexus;
            Assert.True(row.TryGet<LibraryComponents.InstallAction>(LibraryColumns.Actions.InstallComponentKey, out _));
            Assert.Equal(nexus, row.Get<LibraryComponents.ViewChangelogAction>(LibraryColumns.Actions.ViewChangelogComponentKey).IsEnabled.Value);
            Assert.Equal(nexus, row.Get<SharedComponents.ViewModPageAction>(LibraryColumns.Actions.ViewModPageComponentKey).IsEnabled.Value);
            Assert.Equal(nexus, row.TryGet<LibraryComponents.HideUpdatesAction>(LibraryColumns.Actions.HideUpdatesComponentKey, out _));
        }
    }
}
