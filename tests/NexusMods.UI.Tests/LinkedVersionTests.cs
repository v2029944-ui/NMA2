using Microsoft.Extensions.DependencyInjection;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

public sealed class LinkedVersionTests
{
    [Fact]
    public async Task UnavailableNewerArchiveCannotJustifyDeletingAnOlderCopy()
    {
        using var lab = new NmaFixture();
        await lab.Populate();
        await using var services = lab.Open();
        var api = services.GetRequiredService<INmaImportService>();
        var connection = services.GetRequiredService<IConnection>();
        var preview = await api.PreviewAsync(lab.Source, null, default);
        var versions = preview.Mods.Where(x => x.Version.StartsWith("1.11.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, versions.Length);
        var selected = new NmaSelection(versions.Select(x => x.Id).ToArray(), []);
        await api.ConnectAsync(preview, selected, null, default);

        var catalog = VersionCatalog.For(services);
        var obsolete = Assert.Single(await catalog.ReadAsync(null, default), row => row.CanClean);
        Assert.Equal("1.11.4", obsolete.NextVersion);
        var oldId = obsolete.File.Id;
        var tx = connection.Db.BasisTxId;
        var moved = Path.Combine(lab.Root.FullName, "NMA-offline");
        Directory.Move(lab.Archives, moved);

        var unavailable = await catalog.ReadAsync(null, default);
        Assert.Equal(2, unavailable.Length);
        Assert.DoesNotContain(unavailable, row => row.CanClean || row.HasUpdate);
        await Assert.ThrowsAsync<SelectionChangedException>(() => catalog.CleanConfirmedAsync([obsolete], null, default));
        Assert.Equal(tx, connection.Db.BasisTxId);
        Assert.True(LibraryItem.Load(connection.Db, oldId).IsValid());

        Directory.Move(moved, lab.Archives);
        var restored = Assert.Single(await catalog.ReadAsync(null, default), row => row.CanClean);
        Assert.Equal(oldId, restored.File.Id);
        Assert.Equal(1, await catalog.CleanConfirmedAsync([restored], null, default));
        Assert.False(LibraryItem.Load(connection.Db, oldId).IsValid());
        Assert.True(LibraryItem.Load(connection.Db, restored.Next!.Id).IsValid());
    }
}
