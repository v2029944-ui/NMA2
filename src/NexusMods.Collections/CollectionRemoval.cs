using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Collections;

/// <summary>
/// Freeze the entire request before staging a delete. A revision may be installed
/// more than once, including in a profile whose integration is no longer present.
/// </summary>
internal sealed class CollectionRemoval : ITxFunction
{
    private readonly EntityId _target;
    private readonly RemovalScope _scope;
    private readonly CancellationToken _token;
    private readonly EntityId _collection;
    private readonly NexusModsGameId _game;
    private readonly HashSet<EntityId> _groups = [];
    private readonly HashSet<EntityId> _revisions = [];
    private readonly HashSet<(EntityId Revision, EntityId Download)> _downloads = [];

    private CollectionRemoval(IDb db, EntityId target, RemovalScope scope, CancellationToken token)
    {
        _target = target;
        _scope = scope;
        _token = token;
        token.ThrowIfCancellationRequested();
        if (scope == RemovalScope.Collection)
        {
            _collection = target;
            if (db.Datoms(NexusCollectionLoadoutGroup.Collection, target).Count != 0 ||
                db.Datoms(ManagedCollectionLoadoutGroup.Collection, target).Count != 0)
                throw Unavailable();

            foreach (var link in db.Datoms(CollectionRevisionMetadata.Collection, target))
                _revisions.Add(link.E);
        }
        else
        {
            var revision = CollectionRevisionMetadata.Load(db, target);
            if (!revision.IsValid()) throw Unavailable();
            _collection = revision.Collection.Id;
            _revisions.Add(target);
        }

        var collection = CollectionMetadata.Load(db, _collection);
        if (!collection.IsValid() || !db.Connection.ServiceProvider.Registration(collection.GameId).Managed)
            throw Unavailable();
        _game = collection.GameId;
        CollectMembers(db);
    }

    private void CollectMembers(IDb db)
    {
        foreach (var id in _revisions)
        {
            _token.ThrowIfCancellationRequested();
            foreach (var link in db.Datoms(NexusCollectionLoadoutGroup.Revision, id))
            {
                if (_scope is not (RemovalScope.Groups or RemovalScope.InstalledRevision)) throw Unavailable();
                var group = NexusCollectionLoadoutGroup.Load(db, link.E);
                if (!group.IsValid() || group.Collection.Id != _collection) throw Unavailable();
                _groups.Add(link.E);
            }

            if (_scope == RemovalScope.Groups) continue;
            foreach (var download in db.Datoms(CollectionDownload.CollectionRevision, id))
            {
                _token.ThrowIfCancellationRequested();
                var item = CollectionDownload.Load(db, download.E);
                if (!item.IsValid()) throw Unavailable();
                foreach (var link in db.Datoms(NexusCollectionItemLoadoutGroup.Download, download.E))
                    RequireRemovingMember(db, link.E);
                foreach (var link in db.Datoms(NexusCollectionBundledLoadoutGroup.BundleDownload, download.E))
                    RequireRemovingMember(db, link.E);
                foreach (var member in NexusCollectionItemLoadoutGroup.PendingDownload.Find(db, item))
                    RequireRemovingMember(db, member);
                _downloads.Add((id, download.E));
            }
        }
    }

    private void RequireRemovingMember(IDb db, EntityId id)
    {
        var item = LoadoutItem.Load(db, id);
        if (!item.IsValid() || !item.HasParent() || !_groups.Contains(item.ParentId.Value)) throw Unavailable();
    }

    internal static void Stage(ITransaction tx, IDb db, EntityId target, RemovalScope scope, CancellationToken token)
    {
        var plan = new CollectionRemoval(db, target, scope, token);
        foreach (var group in plan._groups) tx.ProtectSubtree(db, group);
        tx.Add(plan);
        foreach (var group in plan._groups) tx.Delete(group, recursive: true);
        if (scope == RemovalScope.Groups) return;
        foreach (var pair in plan._downloads) tx.Delete(pair.Download, recursive: false);
        foreach (var revision in plan._revisions) tx.Delete(revision, recursive: false);
        if (scope == RemovalScope.Collection) tx.Delete(plan._collection, recursive: false);
    }

    public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

    public void Apply(ITransaction tx, IDb basis)
    {
        var current = new CollectionRemoval(basis, _target, _scope, _token);
        if (_collection != current._collection || _game != current._game ||
            !_groups.SetEquals(current._groups) || !_revisions.SetEquals(current._revisions) ||
            !_downloads.SetEquals(current._downloads))
            throw new InvalidOperationException(UiText.VChanged);
    }

    private static InvalidOperationException Unavailable() => new(UiText.GameChangesUnavailable);
}
