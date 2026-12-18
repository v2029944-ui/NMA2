using System.Runtime.CompilerServices;
using NexusMods.Hashing.xxHash3;
using NexusMods.HyperDuck;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

using WinningFile = (EntityId Id, Hash Hash, Size Size, LocationId Location, RelativePath Path, string ItemType);

public partial class ALoadoutSynchronizer
{
    private sealed record FileSelection(LoadoutId Profile, IDb Hashes, WinningFile[] Files);

    private readonly Lock _selectionLock = new();
    private readonly ConditionalWeakTable<IDb, FileSelection> _selection = new();

    // The profile menu and diagnostics both request a sync tree when reactivated.
    // WinningFiles joins the profile to a separately updated game hash database.
    // Reuse the rows only while both snapshots and the profile are unchanged.
    private ReadOnlySpan<WinningFile> CurrentWinningFiles(LoadoutId profile)
    {
        lock (_selectionLock)
        {
            var db = Connection.Db;
            var hashes = _fileHashService.Current;
            if (_selection.TryGetValue(db, out var selection) &&
                selection.Profile == profile &&
                ReferenceEquals(selection.Hashes, hashes))
                return selection.Files;

            var rows = WinningFilesQuery(db, profile).ToArray();
            _selection.Clear();
            _selection.Add(db, new FileSelection(profile, hashes, rows));
            return rows;
        }
    }

    private static Query<WinningFile> WinningFilesQuery(IDb db, LoadoutId loadoutId)
    {
        // TODO: https://github.com/Nexus-Mods/NexusMods.MnemonicDB/issues/183
        return db.Connection.Query<WinningFile>(
            $"SELECT Id, Hash, Size, Path.Location, Path.Path, ItemType::VARCHAR FROM synchronizer.WinningFiles({db}) WHERE Loadout = {loadoutId} ORDER BY ItemType"
        );
    }

    // TODO: https://github.com/Nexus-Mods/NexusMods.MnemonicDB/issues/183
    private static LoadoutSourceItemType ToItemType(string value) => value switch
    {
        "Loadout" => LoadoutSourceItemType.Loadout,
        "Game" => LoadoutSourceItemType.Game,
        "Deleted" => LoadoutSourceItemType.Deleted,
        "Intrinsic" => LoadoutSourceItemType.Intrinsic,
        _ => throw new ArgumentException($"Unknown item type: `{value}`", nameof(value)),
    };
}
