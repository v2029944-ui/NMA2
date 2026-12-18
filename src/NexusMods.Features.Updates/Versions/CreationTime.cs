using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.BuiltInEntities;
using NexusMods.MnemonicDB.Abstractions.Models;

namespace NexusMods.App.UI.Workbench;

internal static class CreationTime
{
    // GetCreatedAt resolves every attribute value to find the earliest transaction.
    // The grid only needs the transaction IDs in the current snapshot.
    internal static DateTimeOffset RowCreatedAt<T>(this T row) where T : IReadOnlyModel<T>
    {
        if (row.Count == 0) return default;
        var first = ulong.MaxValue;
        foreach (var entry in row.Db.Get(row.Id))
            first = Math.Min(first, entry.T.Value);
        var tx = new Transaction.ReadOnly(row.Db, EntityId.From(first));
        return Transaction.Timestamp.Get(tx);
    }
}
