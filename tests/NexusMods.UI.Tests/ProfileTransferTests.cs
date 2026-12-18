using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Games.RedEngine.Cyberpunk2077.Models;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ProfileTransferTests
{
    private static async Task<LoadoutId> CreateAsync(NmaFixture lab, IServiceProvider service)
    {
        var manager = service.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(service), "Ночной город");
        var library = service.GetRequiredService<ILibraryService>();
        var connection = service.GetRequiredService<IConnection>();
        var fs = service.GetRequiredService<IFileSystem>();
        foreach (var key in new[] { "red", "blue" })
        {
            var path = VersionCatalogTests.Archive(lab.Root, "Лампы " + key, "1.0", key);
            var entry = await library.AddLocalFile(fs.FromUnsanitizedFullPath(path));
            await manager.InstallItem(LibraryItem.Load(connection.Db, entry.Id), profile.LoadoutId);
        }

        var groups = Groups(connection.Db, profile.LoadoutId);
        Assert.Equal(2, groups.Length);
        using var tx = connection.BeginTransaction();
        tx.Add(groups[0].Id, LoadoutItem.Disabled, Null.Instance);
        var order = tx.TempId();
        tx.Add(order, SortOrder.Loadout, profile.Id);
        tx.Add(order, SortOrder.SortOrderTypeId, Guid.NewGuid());
        tx.Add(order, SortOrder.LegacyParent, profile.LoadoutId);
        foreach (var (index, folder) in new[] { (0, "red"), (1, "blue") })
        {
            var entry = new SortOrderItem.New(tx) { ParentSortOrderId = order, SortIndex = index };
            _ = new RedModSortOrderItem.New(tx, entry) { SortOrderItem = entry, RedModFolderName = folder };
        }
        await tx.Commit();
        return profile.LoadoutId;
    }

    private static LoadoutItem.ReadOnly[] Groups(IDb db, LoadoutId id) =>
        LoadoutItem.FindByLoadout(db, id).Where(x => x.Contains(LibraryLinkedLoadoutItem.LibraryItem))
            .OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();

    private static string[] Positions(IDb db, LoadoutId id) =>
        LoadoutItemGroupPriority.FindByLoadout(db, id).OrderBy(x => x.Priority)
            .Select(x => x.Target.AsLoadoutItem().Name).ToArray();

    private static string[] Folders(IDb db, LoadoutId id)
    {
        var order = SortOrder.FindByLoadout(db, id).Single();
        Assert.Equal(id, order.ParentEntity.AsT0);
        return SortOrderItem.FindByParentSortOrder(db, order.Id).OrderBy(x => x.SortIndex)
            .Select(x => RedModSortOrderItem.Load(db, x.Id).RedModFolderName.ToString()).ToArray();
    }

    [Fact]
    public async Task PreviewAndImportPreserveSourceLibraryAndActiveProfileAndRemapAllRules()
    {
        using var lab = new NmaFixture();
        await using var service = lab.Open();
        var connection = service.GetRequiredService<IConnection>();
        var manager = service.GetRequiredService<ILoadoutManager>();
        var layouts = service.GetRequiredService<IPortableProfiles>();
        var source = await CreateAsync(lab, service);
        var file = service.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(Path.Combine(lab.Root.FullName, "ночь.nma2profile"));
        var active = GameInstallMetadata.LastSyncedLoadout.Get(Loadout.Load(connection.Db, source).Installation);
        var library = LibraryItem.All(connection.Db).Select(x => x.Id).ToArray();
        var priority = Positions(connection.Db, source);
        Assert.Equal(2, priority.Length);
        var target = (await manager.CopyLoadout(source, suggestedName: "Основа")).LoadoutId;
        var groups = Groups(connection.Db, target);
        using (var tx = connection.BeginTransaction())
        {
            tx.Retract(groups[0].Id, LoadoutItem.Disabled, Null.Instance);
            tx.Add(groups[1].Id, LoadoutItem.Disabled, Null.Instance);
            var rules = LoadoutItemGroupPriority.FindByLoadout(connection.Db, target).OrderByDescending(x => x.Priority).ToArray();
            tx.Add(rules[0].Id, LoadoutItemGroupPriority.Priority, ConflictPriority.From(4));
            tx.Add(rules[1].Id, LoadoutItemGroupPriority.Priority, ConflictPriority.From(18));
            var order = SortOrder.FindByLoadout(connection.Db, target).Single();
            foreach (var item in SortOrderItem.FindByParentSortOrder(connection.Db, order.Id))
                tx.Add(item.Id, SortOrderItem.SortIndex, 1 - item.SortIndex);
            await tx.Commit();
        }

        var snapshot = connection.Db.BasisTxId;
        await layouts.ExportAsync(source, file, default);
        var raw = File.ReadAllText(file.ToString());
        Assert.DoesNotContain(lab.Root.Name, raw);
        Assert.DoesNotContain(".archive", raw);
        Assert.DoesNotContain("red", raw);
        Assert.DoesNotContain("blue", raw);
        var preview = layouts.Preview(target, file, default);
        Assert.Equal("Ночной город", preview.Name);
        Assert.Equal(2, preview.Mods);
        Assert.Equal(1, preview.DisabledItems);
        Assert.Equal(2, preview.Priorities);
        Assert.Equal(2, preview.SortEntries);
        Assert.Equal(6, preview.Changes);
        Assert.Equal(0, layouts.Preview(source, file, default).Changes);
        Assert.Equal(snapshot, connection.Db.BasisTxId);
        var count = Loadout.All(connection.Db).Count();
        var copy = await layouts.ImportAsync(target, file, preview, "Перенос", default);
        var db = connection.Db;
        Assert.Equal(count + 1, Loadout.All(db).Count());
        Assert.NotEqual(target, copy);
        Assert.NotEqual(source, copy);
        Assert.Equal("Перенос", Loadout.Load(db, copy).Name);
        Assert.Equal(LoadoutKind.Default, Loadout.Load(db, copy).LoadoutKind);
        Assert.Equal(active, GameInstallMetadata.LastSyncedLoadout.Get(Loadout.Load(db, copy).Installation));
        Assert.Equal(library, LibraryItem.All(db).Select(x => x.Id));
        Assert.Equal(new[] { true, false }, Groups(db, copy).Select(g => g.Contains(LoadoutItem.Disabled)));
        Assert.Equal(new[] { true, false }, Groups(db, source).Select(g => g.Contains(LoadoutItem.Disabled)));
        Assert.Equal(new[] { false, true }, Groups(db, target).Select(g => g.Contains(LoadoutItem.Disabled)));
        Assert.Equal(priority, Positions(db, source));
        Assert.Equal(priority, Positions(db, copy));
        Assert.Equal(priority.Reverse(), Positions(db, target));
        Assert.Equal(new[] { "red", "blue" }, Folders(db, source));
        Assert.Equal(new[] { "red", "blue" }, Folders(db, copy));
        Assert.Equal(new[] { "blue", "red" }, Folders(db, target));
        Assert.All(LoadoutItemGroupPriority.FindByLoadout(db, copy), x => Assert.Equal(copy, x.Target.AsLoadoutItem().LoadoutId));
        Assert.Equal(0, layouts.Preview(copy, file, default).Changes);
    }

    [Fact]
    public async Task RejectsStalePreviewUnknownItemsDuplicateRanksAndExtraPropertiesWithoutWrites()
    {
        using var lab = new NmaFixture();
        await using var service = lab.Open();
        var source = await CreateAsync(lab, service);
        var layouts = service.GetRequiredService<IPortableProfiles>();
        var db = service.GetRequiredService<IConnection>();
        var different = await service.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(service), "Пустой");
        var path = Path.Combine(lab.Root.FullName, "layout.nma2profile");
        var file = service.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path);
        await layouts.ExportAsync(source, file, default);
        var original = File.ReadAllText(path);
        var preview = layouts.Preview(source, file, default);
        var before = db.Db.BasisTxId;
        Assert.Throws<InvalidDataException>(() => layouts.Preview(different.LoadoutId, file, default));
        await Assert.ThrowsAsync<ArgumentException>(() => layouts.ImportAsync(source, file, preview, "НОЧНОЙ ГОРОД", default));
        await Assert.ThrowsAsync<InvalidDataException>(() => layouts.ImportAsync(source, file, preview, "x\ny", default));

        var tamper = new Action<JsonNode>[]
        {
            x => x["Disabled"]![0] = "unknown",
            x => x["Priorities"]![0] = x["Priorities"]![1]!.DeepClone(),
            x => x["Orders"]![0]!["Entries"]![1] = "missing",
            x => x["Orders"]![0]!["Entries"] = new JsonArray(),
            x => x["Orders"]![0] = null,
            x => x["Game"] = 0,
            x => x["Format"] = 2,
        };
        foreach (var change in tamper)
        {
            var data = JsonNode.Parse(original)!;
            change(data);
            File.WriteAllText(path, data.ToJsonString());
            Assert.Throws<InvalidDataException>(() => layouts.Preview(source, file, default));
        }
        File.WriteAllText(path, original.Replace("{\"Format\"", "{\"Directory\":\"/\",\"Format\""));
        Assert.Throws<JsonException>(() => layouts.Preview(source, file, default));
        File.WriteAllText(path, original + " ");
        await Assert.ThrowsAsync<InvalidDataException>(() => layouts.ImportAsync(source, file, preview, "Copy", default));
        File.WriteAllText(path, original);
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => layouts.ImportAsync(source, file, preview, "Copy", stopped.Token));
        Assert.Equal(before, db.Db.BasisTxId);

        using (var tx = db.BeginTransaction())
        {
            tx.Add(Groups(db.Db, source)[1].Id, LoadoutItem.Disabled, Null.Instance);
            await tx.Commit();
        }
        var afterChange = db.Db.BasisTxId;
        await Assert.ThrowsAsync<InvalidDataException>(() => layouts.ImportAsync(source, file, preview, "Copy", default));
        Assert.Equal(afterChange, db.Db.BasisTxId);
        Assert.Equal(original, File.ReadAllText(path));
    }
}
