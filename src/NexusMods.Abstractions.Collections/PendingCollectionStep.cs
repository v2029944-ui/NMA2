using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;

namespace NexusMods.Abstractions.Collections;

/// <summary>
/// A resumable step belongs to the loadout group that owns the unfinished work.
/// The existing UpdateDocument fields share the group's transaction and lifetime.
/// </summary>
public sealed class PendingCollectionStep<T>
{
    internal string Key { get; }
    internal Func<T, string> Payload { get; }

    internal PendingCollectionStep(string key, Func<T, string> payload)
    {
        Key = key;
        Payload = payload;
    }

    /// <summary>Only unfinished groups have a document with this indexed key.</summary>
    public IEnumerable<EntityId> Find(IDb db, T value)
    {
        var payload = Payload(value);
        return UpdateDocument.FindByKey(db, Key)
            .Where(document => document.IsValid() && string.Equals(document.Payload, payload, StringComparison.Ordinal))
            .Select(document => document.Id);
    }
}
