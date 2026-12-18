using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.Models;
using NexusMods.Sdk.Library;

namespace NexusMods.Abstractions.Collections;

/// <summary>Read and write pending collection work atomically with the related files.</summary>
public static class CollectionInstallState
{
    /// <summary>Record the next step on the owning group.</summary>
    public static void Add<T>(this ITransaction tx, EntityId id, PendingCollectionStep<T> step, T value)
    {
        ArgumentNullException.ThrowIfNull(tx);
        ArgumentNullException.ThrowIfNull(step);
        tx.Add(id, UpdateDocument.Key, step.Key);
        tx.Add(id, UpdateDocument.Payload, step.Payload(value));
    }

    /// <summary>Clear a completed step in the commit that publishes its result.</summary>
    public static void Retract<T>(this ITransaction tx, EntityId id, PendingCollectionStep<T> step, T value)
    {
        ArgumentNullException.ThrowIfNull(tx);
        ArgumentNullException.ThrowIfNull(step);
        tx.Retract(id, UpdateDocument.Key, step.Key);
        tx.Retract(id, UpdateDocument.Payload, step.Payload(value));
    }

    /// <summary>Check a group's own database snapshot.</summary>
    public static bool Contains<TModel, T>(this TModel group, PendingCollectionStep<T> step)
        where TModel : IReadOnlyModel<TModel>
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(step);
        var document = UpdateDocument.Load(group.Db, group.Id);
        return document.IsValid() && string.Equals(document.Key, step.Key, StringComparison.Ordinal);
    }

    /// <summary>Only these two group documents travel with a copy of a profile.</summary>
    public static bool ShouldCopy(IDb db, EntityId id)
    {
        var document = UpdateDocument.Load(db, id);
        return document.IsValid() &&
               (string.Equals(document.Key, NexusCollectionLoadoutGroup.SetupPending.Key, StringComparison.Ordinal) ||
                string.Equals(document.Key, NexusCollectionItemLoadoutGroup.PendingDownload.Key, StringComparison.Ordinal));
    }
}
