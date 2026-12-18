using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Workbench;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

public sealed class InferredVersionTests
{
    [Fact]
    public async Task FilenamePreviewsAreReusedButCannotStandInForAnUnreadableManifest()
    {
        using var lab = new NmaFixture();
        await using var services = lab.Open();
        var connection = services.GetRequiredService<IConnection>();
        var path = VersionCatalogTests.Archive(lab.Root, "Река", "1.0", "bridge");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        using (var manifest = zip.CreateEntry("Mods/Bridge/manifest.json").Open())
            manifest.Write("{"u8);
        var added = Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([path], default));
        var file = LibraryFile.Load(connection.Db, added.Id);
        var catalog = new VersionCatalog(services);
        var first = catalog.DisplayDetails(file, out var complete);
        Assert.False(complete);
        Assert.Equal("1.0", first.Version);
        Assert.Same(first, catalog.DisplayDetails(file, out _));
        Assert.False(catalog.TryGetDetails(file, out _));
        Assert.Empty((await catalog.ReadDetailsAsync(file, default)).Family);
        Assert.Same(first, catalog.DisplayDetails(file, out complete));
        Assert.False(complete);
        Assert.False(catalog.TryGetDetails(file, out _));

        using var tx = connection.BeginTransaction();
        tx.Add(file.Id, LibraryFile.FileName, (RelativePath)"Река v1.1.zip");
        var renamed = LibraryFile.Load((await tx.Commit()).Db, file.Id);
        var preview = catalog.DisplayDetails(renamed, out complete);
        Assert.False(complete);
        Assert.Equal("1.1", preview.Version);
        Assert.Same(preview, catalog.DisplayDetails(renamed, out _));
        Assert.Empty((await catalog.ReadDetailsAsync(renamed, default)).Family);
        Assert.False(catalog.TryGetDetails(renamed, out _));
    }

    [Fact]
    public async Task InferredVersionIsReplacedWhenTheArchiveScanCompletes()
    {
        using var lab = new NmaFixture();
        await using var services = lab.Open();
        var connection = services.GetRequiredService<IConnection>();
        var path = VersionCatalogTests.Archive(lab.Root, "Река", "1.0", "bridge");
        var added = Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([path], default));
        var file = LibraryFile.Load(connection.Db, added.Id);
        var catalog = new VersionCatalog(services);
        var preview = catalog.DisplayDetails(file, out var complete);
        Assert.False(complete);
        Assert.Null(preview.Anchor);

        var scan = await catalog.ReadDetailsAsync(file, default);
        Assert.NotNull(scan.Anchor);
        Assert.Same(scan, catalog.DisplayDetails(file, out complete));
        Assert.True(complete);
        Assert.True(catalog.TryGetDetails(file, out var cached));
        Assert.Same(scan, cached);
    }
}
