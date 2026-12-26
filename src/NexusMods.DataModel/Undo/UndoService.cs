using System.Collections.Frozen;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.HyperDuck;
using NexusMods.MnemonicDB.Abstractions.Attributes;
using NexusMods.Sdk.Library;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.MnemonicDB.Abstractions.IndexSegments;
using NexusMods.MnemonicDB.Abstractions.Models;
using NexusMods.MnemonicDB.Abstractions.Query;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Loadouts;
using GameInstallMetadata = NexusMods.Sdk.Games.GameInstallMetadata;

namespace NexusMods.DataModel.Undo;

/// <summary>
/// Service for undoing loadout changes, getting restore points, etc.
/// </summary>
public class UndoService
{
    private readonly IConnection _conn;

    /// <summary>
    /// DI constructor
    /// </summary>
    /// <param name="connection"></param>
    public UndoService(IConnection connection)
    {
        _conn = connection;
    }

    /// <summary>
    /// Get a query of all the valid restore points (revisions) for the given loadout.
    /// </summary>
    public List<LoadoutRevisionWithStats> RevisionsFor(EntityId loadout)
    {
        var revisions = _conn.Query<(EntityId TxId, DateTimeOffset Timestamp)>($"SELECT Id, Timestamp FROM undo.LoadoutRevisionsWithMetadata({_conn}, {loadout})")
            .Select(row => LoadoutStats(_conn, new LoadoutRevision(loadout, row.TxId, row.Timestamp)))
            .ToList();
        return revisions;
    }

    /// <summary>
    /// This will be expanded in the future to diff loadout states, but for now just grab the mod count
    /// </summary>
    private static LoadoutRevisionWithStats LoadoutStats(IConnection conn, LoadoutRevision revision)
    {
        var newDb = conn.AsOf(TxId.From(revision.TxEntity.Value));
        var result = newDb.Connection.Query<long>($"SELECT COUNT(*) FROM mdb_LibraryLinkedLoadoutItem(Db=>{newDb}) WHERE Loadout = {revision.EntityId}").First();
        return new LoadoutRevisionWithStats(revision, (int)result);
    }

    /// <summary>
    /// Attributes to ignore when undoing loadouts. Any of these attributes will not be reverted, and the entities pointed to
    /// in the E or V parts of the datom will not be traversed during the revert process.
    /// </summary>
    private static readonly IAttribute[] IgnoreAttributes =
    [
        GameInstallMetadata.LastSyncedLoadoutId,
        GameInstallMetadata.LastSyncedLoadoutTransactionId,
        DiskStateEntry.GameId,
        LocalGameChange.GameId,
        Loadout.LastAppliedDateTime,
        ManagedCollectionLoadoutGroup.Collection,
    ];

    /// <summary>
    /// Reverts the given loadout to the given revision.
    /// </summary>
    /// <remarks>
    /// Only the profile itself and the records it owns (entities whose LoadoutItem.Loadout attribute is this profile)
    /// are reconciled, in both the current and the target database. Shared objects (library items, collections,
    /// installation metadata, ...) are never traversed and never modified: references to them are only reverted on the
    /// owned entity that holds the reference datom. A library reference that is being re-added is guarded with the same
    /// availability contract as regular writes (not reserved, usable, not nested under an unusable archive), so a
    /// deleted link cannot be restored onto a reserved, unavailable or nested archive. On any ownership, archive or
    /// basis doubt the revert is refused before commit, and no snapshot datom is written.
    /// </remarks>
    public async Task RevertTo(LoadoutRevision revisionRevision)
    {
        await RestoreAtBasisAsync(revisionRevision, _conn.Db).ConfigureAwait(false);
    }

    private async Task RestoreAtBasisAsync(LoadoutRevision revisionRevision, IDb currentDb)
    {
        var profile = currentDb.RequireWritableProfile(LoadoutId.From(revisionRevision.EntityId));

        // Historical revisions must be recorded revisions of this profile (a LastAppliedDateTime transaction or an
        // explicit LoadoutSnapshot transaction of this loadout). The current basis transaction is additionally accepted
        // as an explicit snapshot of the current state; ownership checks below still prevent any foreign data transfer.
        var isCurrentBasis = revisionRevision.TxEntity.Equals(EntityId.From(currentDb.BasisTxId.Value));
        if (!isCurrentBasis)
        {
            var revisionBelongsToProfile = _conn.Query<(EntityId TxId, DateTimeOffset Timestamp)>(
                    $"SELECT Id, Timestamp FROM undo.LoadoutRevisionsWithMetadata({_conn}, {revisionRevision.EntityId})")
                .Any(row => row.TxId.Equals(revisionRevision.TxEntity));
            if (!revisionBelongsToProfile)
                throw new InvalidOperationException("The revision does not belong to the loadout.");
        }

        var revertDb = _conn.AsOf(TxId.From(revisionRevision.TxEntity.Value));
        var previous = revertDb.RequireWritableProfile(profile.LoadoutId);
        if (profile.LoadoutKind != LoadoutKind.Default || previous.LoadoutKind != LoadoutKind.Default)
            throw new InvalidOperationException("Only regular profiles can be restored.");
        if (previous.InstallationId != profile.InstallationId)
            throw new InvalidOperationException("Cannot restore a revision from another installation.");

        var ignoreAttrs = IgnoreAttributes.Select(a => currentDb.AttributeCache.GetAttributeId(a.Id)).ToFrozenSet();

        var ownedNow = OwnedRecords(currentDb, profile.LoadoutId);
        var ownedThen = OwnedRecords(revertDb, profile.LoadoutId);
        var (restoredDescriptors, restoredLibraryItems) =
            CollectRestoredReferences(currentDb, revertDb, profile.LoadoutId, ownedNow);

        using var tx = _conn.BeginTransaction();
        tx.ProtectProfile(currentDb, profile.LoadoutId);
        tx.Add(new UndoGuard(currentDb.BasisTxId));
        foreach (var libraryItem in restoredLibraryItems)
            tx.ProtectAvailableArchive(currentDb, libraryItem);
        foreach (var descriptor in restoredDescriptors)
            tx.ProtectAvailableArchive(currentDb, descriptor, readDescriptor: true);

        foreach (var entity in ownedNow.Union(ownedThen))
        {
            // An id missing from one ownership set must be absent from that database.
            // Otherwise it belongs to a different owner or has conflicting metadata.
            if ((!ownedNow.Contains(entity) && HasAnyDatoms(currentDb, entity)) ||
                (!ownedThen.Contains(entity) && HasAnyDatoms(revertDb, entity)))
                throw new InvalidOperationException("Cannot restore an item with a conflicting owner.");

            Reconcile(entity, currentDb.Datoms(entity), revertDb.Datoms(entity), tx, ignoreAttrs);
        }

        tx.Add(EntityId.From(TxId.Tmp.Value), LoadoutSnapshot.Snapshot, profile.Id);
        await tx.Commit().ConfigureAwait(false);
    }

    private static (HashSet<LibraryItemId> Descriptors, HashSet<LibraryItemId> LibraryItems) CollectRestoredReferences(
        IDb currentDb, IDb revertDb, LoadoutId loadoutId, HashSet<EntityId> ownedNow)
    {
        var restoredDescriptors = new HashSet<LibraryItemId>();

        // Collection and bundled group descriptors are direct references, independent of the installer's link.
        void CheckDescriptor(LoadoutItem.ReadOnly item, ReferenceAttribute<NexusModsCollectionLibraryFile> field)
        {
            if (!revertDb.AttributeCache.Has(field.Id) || !field.TryGetValue(item, out var id)) return;
            if (!LibraryItem.Load(currentDb, id).IsValid())
                throw new InvalidOperationException("The revision references a missing library item.");

            if (!ownedNow.Contains(item.Id) || !field.TryGetValue(LoadoutItem.Load(currentDb, item.Id), out var now) ||
                !now.Equals(id))
                restoredDescriptors.Add(LibraryItemId.From(id));
        }

        var restoredLibraryItems = new HashSet<LibraryItemId>();
        foreach (var item in LoadoutItem.FindByLoadout(revertDb, loadoutId))
        {
            CheckDescriptor(item, NexusCollectionLoadoutGroup.LibraryFile);
            CheckDescriptor(item, NexusCollectionBundledLoadoutGroup.CollectionLibraryFile);
            if (!LibraryLinkedLoadoutItem.LibraryItem.TryGetValue(item, out var source))
                continue;

            if (!LibraryItem.Load(currentDb, source).IsValid())
                throw new InvalidOperationException("The revision references a missing library item.");

            // Only a reference that is actually being re-added is guarded: an untouched reference to a shared
            // archive must keep working even when another profile holding it is no longer editable.
            if (!ownedNow.Contains(item.Id) ||
                !LibraryLinkedLoadoutItem.LibraryItem.TryGetValue(LoadoutItem.Load(currentDb, item.Id), out var currentSource) ||
                !currentSource.Equals(source))
                restoredLibraryItems.Add(LibraryItemId.From(source));
        }

        return (restoredDescriptors, restoredLibraryItems);
    }

    private static HashSet<EntityId> OwnedRecords(IDb db, LoadoutId owner)
    {
        var result = new HashSet<EntityId> { Loadout.Load(db, owner).Id };
        foreach (var item in LoadoutItem.FindByLoadout(db, owner))
        {
            db.RequireWritableItem(item.Id, owner);
            result.Add(item.Id);
            foreach (var child in LoadoutItem.FindByParent(db, item.Id))
            {
                if (!child.IsValid() || child.LoadoutId != owner)
                    throw new InvalidOperationException("A child belongs to another profile.");
            }

            foreach (var rank in LoadoutItemGroupPriority.FindByTarget(db, item.Id))
            {
                if (!rank.IsValid() || rank.LoadoutId != owner)
                    throw new InvalidOperationException("A priority belongs to another profile.");
            }
        }

        foreach (var rank in LoadoutItemGroupPriority.FindByLoadout(db, owner))
        {
            if (!rank.IsValid() || !result.Contains(rank.TargetId.Value) ||
                !LoadoutItemGroup.Load(db, rank.TargetId.Value).IsValid())
                throw new InvalidOperationException("The priority targets an unavailable group.");
            result.Add(rank.Id);
        }
        return result;
    }

    /// <summary>
    /// Reconciles the non-ignored datoms of an owned entity: retracts what is present only in the current state and
    /// adds what is present only in the desired state. Reference values are written only on the owned entity itself,
    /// never on the referenced entity.
    /// </summary>
    private static void Reconcile(EntityId entity, EntitySegment currentState, EntitySegment desiredState, ITransaction tx, FrozenSet<AttributeId> ignoreAttrs)
    {
        foreach (var avData in currentState.GetAVEnumerable())
        {
            if (ignoreAttrs.Contains(avData.A))
                continue;

            if (!desiredState.Contains(avData))
                tx.Add(entity, avData.A, avData.ValueType, avData.Value.Span, true);
        }

        foreach (var datom in desiredState.GetAVEnumerable())
        {
            if (ignoreAttrs.Contains(datom.A))
                continue;

            if (!currentState.Contains(datom))
                tx.Add(entity, datom.A, datom.ValueType, datom.Value.Span);
        }
    }

    private static bool HasAnyDatoms(IDb db, EntityId entity)
    {
        foreach (var _ in db.Datoms(entity).GetAVEnumerable())
            return true;
        return false;
    }

    // The selected revision is historical, but all checks and writes must still
    // refer to the exact live basis that authorized the restore.
    private sealed class UndoGuard(TxId expected) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            if (basis.BasisTxId != expected)
                throw new InvalidOperationException("The database changed while preparing the restore.");
        }
    }
}
