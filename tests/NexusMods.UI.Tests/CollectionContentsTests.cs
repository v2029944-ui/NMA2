using System.IO.Compression;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.CollectionDownload;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionContentsTests(AvaloniaApp app)
{
    [Theory]
    [InlineData(2, 0)]
    [InlineData(1, 2)]
    [InlineData(0, 2)]
    public async Task BundledItemsHaveRowsAndDoNotNeedASeparateDownload(int required, int optional)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var provider = CollectionRepeatTests.ServicesFor(fixture);
        var profile = await provider.GetRequiredService<ILoadoutManager>()
            .CreateLoadout(NmaFixture.Game(provider), "Вкладки коллекции");
        var path = Path.Combine(fixture.Root.FullName, "bundled-mods.zip");
        var names = Enumerable.Range(1, required + optional).Select(n => $"part-{n}").ToArray();
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var name in names)
            {
                using var file = archive.CreateEntry($"bundled/{name}/archive/pc/mod/{name}.archive").Open();
                file.WriteByte((byte)name[^1]);
            }
            using var manifest = archive.CreateEntry("collection.json").Open();
            JsonSerializer.Serialize(manifest, new
            {
                info = new { name = "Предметы", domainName = "cyberpunk2077" },
                mods = names.Select((name, index) => new
                {
                    name,
                    version = "1.0",
                    domainName = "cyberpunk2077",
                    optional = index >= required,
                    source = new { type = "bundle", fileExpression = name },
                }),
            });
        }

        var entry = await provider.GetRequiredService<ILibraryService>()
            .AddLocalFile(provider.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path));
        var db = provider.GetRequiredService<IConnection>();
        var slug = CollectionSlug.From("mylabx");
        var number = RevisionNumber.From(1);
        using var tx = db.BeginTransaction();
        tx.Add(entry.Id, NexusModsCollectionLibraryFile.CollectionSlug, slug);
        tx.Add(entry.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, number);
        var saved = await tx.Commit();
        var libraryFile = NexusModsCollectionLibraryFile.Load(saved.Db, entry.Id);
        var revision = await provider.GetRequiredService<NexusModsLibrary>()
            .GetOrAddCollectionRevision(libraryFile, slug, number, default);
        Assert.Equal(required, CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Required).Length);
        Assert.Equal(optional, CollectionDownloader.GetItems(revision, CollectionDownloader.ItemType.Optional).Length);

        await WindowHost.OnUi(async () =>
        {
            var model = ActivatorUtilities.CreateInstance<CollectionDownloadViewModel>(provider, revision, profile.LoadoutId);
            var view = new CollectionDownloadView { ViewModel = model };
            var window = new Window { Width = 1152, Height = 810, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
                Assert.True(view.IsLoaded);

                T Named<T>(string name) where T : Control =>
                    view.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing control {name}");

                Assert.Equal(string.Format(UiText.ModCount, names.Length), Named<TextBlock>("NumDownloads").Text);
                Assert.Equal(required.ToString("N0"), Named<TextBlock>("RequiredDownloadsCount").Text);
                Assert.Equal(optional.ToString("N0"), Named<TextBlock>("OptionalDownloadsCount").Text);
                var optionalTab = Named<TabItem>("OptionalTab");
                Assert.Equal(optional > 0, optionalTab.IsVisible);
                var grid = Named<TreeDataGrid>("DownloadsTree");
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));

                async Task CheckRows(int count, CollectionDownloadsFilter filter)
                {
                    while (grid.Source?.Rows.Count != count || !grid.IsEffectivelyVisible)
                    {
                        await Task.Delay(25, limit.Token);
                        window.UpdateLayout();
                    }

                    using var populated = window.CaptureRenderedFrame();
                    Assert.NotNull(populated);
                    Assert.Equal(filter, model.TreeDataGridAdapter.Filter.Value);
                    Assert.Equal(count, grid.Source.Rows.Count);
                    Assert.True(grid.IsEffectivelyVisible);
                    Assert.False(Named<Control>("ButtonDownloadRequiredItems").IsVisible);
                    Assert.False(Named<Control>("ButtonDownloadOptionalItems").IsVisible);
                }

                if (required > 0)
                {
                    await CheckRows(required, CollectionDownloadsFilter.OnlyRequired);
                    Assert.True(Named<Control>("ButtonInstallRequiredItems").IsEffectivelyVisible);
                }
                else
                {
                    Assert.True(Named<Control>("ButtonViewOptionalMods").IsEffectivelyVisible);
                }

                if (optional > 0)
                {
                    var tabs = Named<TabControl>("TabControl");
                    tabs.SelectedItem = optionalTab;
                    await CheckRows(optional, CollectionDownloadsFilter.OnlyOptional);
                    tabs.SelectedItem = Named<TabItem>("RequiredTab");
                    window.UpdateLayout();
                    using var restored = window.CaptureRenderedFrame();
                    Assert.NotNull(restored);
                    if (required > 0) await CheckRows(required, CollectionDownloadsFilter.OnlyRequired);
                    else Assert.True(Named<Control>("ButtonViewOptionalMods").IsEffectivelyVisible);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }
}
