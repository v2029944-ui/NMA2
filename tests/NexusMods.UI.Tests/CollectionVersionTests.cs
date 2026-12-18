using System.IO.Compression;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages.CollectionDownload;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.App.UI.Workbench;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk.Hashes;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionVersionTests(AvaloniaApp app)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BundledVersionsAreVisibleBeforeAndAfterInstall(bool installed)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var provider = CollectionRepeatTests.ServicesFor(fixture);
        var profile = await provider.GetRequiredService<ILoadoutManager>()
            .CreateLoadout(NmaFixture.Game(provider), "Версии вложенных модов");
        var (file, revision) = await CollectionRepeatTests.Import(provider, fixture, omitLast: false);
        CollectionLoadoutPageContext? context = null;
        if (installed)
        {
            var required = CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required);
            var group = await InstallCollectionJob.Create(provider, profile.LoadoutId, file, revision, required);
            context = new CollectionLoadoutPageContext { LoadoutId = profile.LoadoutId, GroupId = group.AsCollectionGroup() };
        }

        await WindowHost.OnUi(async () =>
        {
            UserControl page = context is null
                ? new CollectionDownloadView
                {
                    ViewModel = ActivatorUtilities.CreateInstance<CollectionDownloadViewModel>(provider, revision, profile.LoadoutId),
                }
                : new CollectionLoadoutView
                {
                    ViewModel = ActivatorUtilities.CreateInstance<CollectionLoadoutViewModel>(provider, context),
                };
            var labels = await VisibleVersions(page, installed ? "TreeDataGrid" : "DownloadsTree", 20);
            Assert.All(labels.Values, value => Assert.Equal("1.0", value));
        });
    }

    [Fact]
    public async Task ExternalRowsSharingOneHashHaveTheirOwnDeclaredVersion()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var provider = CollectionRepeatTests.ServicesFor(fixture);
        var profile = await provider.GetRequiredService<ILoadoutManager>()
            .CreateLoadout(NmaFixture.Game(provider), "Внешние моды");
        var path = Path.Combine(fixture.Root.FullName, "external-versions.zip");
        var source = new
        {
            type = "browse",
            md5 = Md5Value.FromHex("AB07ACBB1E496801937ADFA772424BF7"),
            url = "https://www.nexusmods.com/cyberpunk2077",
        };
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var manifest = zip.CreateEntry("collection.json").Open())
        {
            JsonSerializer.Serialize(manifest, new
            {
                info = new { name = "Выбор компонентов", domainName = "cyberpunk2077" },
                mods = new[] { " v1.21 ", "2.0-beta", " " }.Select((version, i) =>
                    new { name = $"part-{i}", version, domainName = "cyberpunk2077", source }),
            });
        }
        var entry = await provider.GetRequiredService<ILibraryService>()
            .AddLocalFile(provider.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path));
        var slug = CollectionSlug.From("mylabx");
        var number = RevisionNumber.From(1);
        using var tx = provider.GetRequiredService<IConnection>().BeginTransaction();
        tx.Add(entry.Id, NexusModsCollectionLibraryFile.CollectionSlug, slug);
        tx.Add(entry.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, number);
        var saved = await tx.Commit();
        var file = NexusModsCollectionLibraryFile.Load(saved.Db, entry.Id);
        var revision = await provider.GetRequiredService<NexusModsLibrary>().GetOrAddCollectionRevision(file, slug, number, default);

        await WindowHost.OnUi(async () =>
        {
            var page = new CollectionDownloadView
            {
                ViewModel = ActivatorUtilities.CreateInstance<CollectionDownloadViewModel>(provider, revision, profile.LoadoutId),
            };
            var labels = await VisibleVersions(page, "DownloadsTree", 3, unspecified: 1);
            Assert.Equal(3, labels.Count);
            Assert.Equal("v1.21", labels["part-0"]);
            Assert.Equal("2.0-beta", labels["part-1"]);
            Assert.Equal("—", labels["part-2"]);
        });
    }

    private static async Task<Dictionary<string, string>> VisibleVersions(UserControl view, string name, int total, int unspecified = 0)
    {
        var window = new Window { Width = 1152, Height = 810, Content = view };
        try
        {
            window.Show();
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            Assert.True(view.IsLoaded);
            var grid = Assert.IsType<TreeDataGrid>(view.FindControl<TreeDataGrid>(name));
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                await Task.Delay(30, limit.Token);
                window.UpdateLayout();
                var cells = grid.GetVisualDescendants().OfType<VersionLink>().Where(c => c.IsEffectivelyVisible).ToArray();
                if (grid.Source?.Rows.Count != total || cells.Length < Math.Min(3, total)) continue;
                var labels = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var cell in cells)
                {
                    var model = Assert.IsType<CompositeItemModel<EntityId>>(cell.DataContext);
                    Assert.True(model.GetOptional<VersionComponent>(LibraryColumns.ItemVersion.CurrentVersionComponentKey).HasValue);
                    var nameComponent = model.Get<NameComponent>(SharedColumns.Name.NameComponentKey);
                    var value = cell.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t => t.IsEffectivelyVisible);
                    if (value is null) break;
                    labels.Add(nameComponent.Value.Value, value.Text ?? string.Empty);
                }

                if (labels.Count != cells.Length || labels.Values.Count(value => value == "—") > unspecified) continue;
                Assert.All(labels.Values, value => Assert.False(string.IsNullOrWhiteSpace(value)));
                return labels;
            }
        }
        finally
        {
            window.Close();
        }
    }
}
