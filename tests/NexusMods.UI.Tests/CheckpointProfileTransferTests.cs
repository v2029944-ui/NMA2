using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Paths;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CheckpointProfileTransferTests
{
    [Fact]
    public async Task ExportsTheSavedStateAndOnlyAcceptsAWritableProfileAsTheImportBase()
    {
        using var lab = new NmaFixture();
        await using var service = lab.Open();
        var manager = service.GetRequiredService<ILoadoutManager>();
        var layouts = service.GetRequiredService<IPortableProfiles>();
        var library = service.GetRequiredService<ILibraryService>();
        var connection = service.GetRequiredService<IConnection>();
        var fs = service.GetRequiredService<IFileSystem>();
        var live = (await manager.CreateLoadout(NmaFixture.Game(service), "Live")).LoadoutId;
        foreach (var key in new[] { "red", "blue" })
        {
            var path = VersionCatalogTests.Archive(lab.Root, "Lights " + key, "1.0", key);
            var entry = await library.AddLocalFile(fs.FromUnsanitizedFullPath(path));
            await manager.InstallItem(LibraryItem.Load(connection.Db, entry.Id), live);
        }

        var group = LoadoutItem.FindByLoadout(connection.Db, live)
            .First(item => item.Contains(LibraryLinkedLoadoutItem.LibraryItem));
        using (var tx = connection.BeginTransaction())
        {
            tx.Add(group.Id, LoadoutItem.Disabled, Null.Instance);
            await tx.Commit();
        }
        var point = await manager.CopyLoadout(live, suggestedName: "Before", asCheckpoint: true);
        using (var tx = connection.BeginTransaction())
        {
            tx.Retract(group.Id, LoadoutItem.Disabled, Null.Instance);
            await tx.Commit();
        }

        var basis = connection.Db.BasisTxId;
        var file = fs.FromUnsanitizedFullPath(Path.Combine(lab.Root.FullName, "before.nma2profile"));
        await layouts.ExportAsync(point.LoadoutId, file, default);
        var preview = layouts.Preview(live, file, default);
        Assert.Equal("Before", preview.Name);
        Assert.Equal(2, preview.Mods);
        Assert.Equal(2, preview.Priorities);
        Assert.Equal(1, preview.DisabledItems);
        Assert.Equal(1, preview.Changes);
        Assert.Throws<InvalidDataException>(() => layouts.Preview(point.LoadoutId, file, default));
        Assert.Equal(basis, connection.Db.BasisTxId);

        var copy = await layouts.ImportAsync(live, file, preview, "From snapshot", default);
        Assert.Equal(0, layouts.Preview(copy, file, default).Changes);
        Assert.Equal(1, layouts.Preview(live, file, default).Changes);
        Assert.Equal(LoadoutKind.Checkpoint, Loadout.Load(connection.Db, point.LoadoutId).LoadoutKind);
        Assert.Equal(LoadoutKind.Default, Loadout.Load(connection.Db, copy).LoadoutKind);
    }
}
