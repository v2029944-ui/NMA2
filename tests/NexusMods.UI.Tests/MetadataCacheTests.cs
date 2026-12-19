using Microsoft.Extensions.DependencyInjection;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

public class MetadataCacheTests
{
    [Fact]
    public async Task ConcurrentReadersSharePackageMetadataAndRefreshAfterRename()
    {
        using var lab = new NmaFixture();
        await using var services = lab.Open();
        var connection = services.GetRequiredService<IConnection>();
        var catalog = VersionCatalog.For(services);
        var path = VersionCatalogTests.Archive(lab.Root, "River", "1.0", "bridge");
        var added = Assert.Single(await catalog.AddArchivesAsync([path], default));
        var file = LibraryFile.Load(connection.Db, added.Id);
        var second = new VersionCatalog(services);
        var results = await Task.WhenAll(Enumerable.Range(0, 24)
            .Select(_ => Task.Run(() => second.ReadDetailsAsync(file, default))));
        Assert.All(results, result => Assert.Same(results[0], result));
        Assert.Equal("1.0", results[0].Version);

        using var tx = connection.BeginTransaction();
        tx.Add(file.Id, LibraryFile.FileName, (RelativePath)"River v1.1.zip");
        var next = LibraryFile.Load((await tx.Commit()).Db, file.Id);
        Assert.False(second.TryGetDetails(next, out _));
        Assert.Equal("1.1", (await second.ReadDetailsAsync(next, default)).Version);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.ReadDetailsAsync(next, cancelled.Token));
    }
}
