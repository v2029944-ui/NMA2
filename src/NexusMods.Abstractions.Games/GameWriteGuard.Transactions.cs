using System.Runtime.CompilerServices;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Abstractions.Games;

internal static partial class GameWriteGuard
{
    internal static bool CanEditProfile(this IDb db, LoadoutId id) => CanEdit(Loadout.Load(db, id));

    private static bool CanEdit(Loadout.ReadOnly profile) =>
        profile.IsValid() &&
        GameInstallMetadata.GameId.TryGetValue(profile.Installation, out var nexus) &&
        profile.Db.Connection.ServiceProvider.Registration(nexus).Managed;

    internal static Loadout.ReadOnly RequireWritableProfile(this IDb db, LoadoutId id)
    {
        var profile = Loadout.Load(db, id);
        return CanEdit(profile) ? profile : throw new InvalidOperationException(ReadOnly);
    }

    internal static bool CanEditItem(this IDb db, EntityId itemId, LoadoutId? expected = null) =>
        CanEdit(LoadoutItem.Load(db, itemId), expected);

    internal static LoadoutItem.ReadOnly RequireWritableItem(this IDb db, EntityId itemId, LoadoutId? expected = null)
    {
        var item = LoadoutItem.Load(db, itemId);
        return CanEdit(item, expected) ? item : throw new InvalidOperationException(ReadOnly);
    }

    private static bool CanEdit(LoadoutItem.ReadOnly item, LoadoutId? expected)
    {
        if (!item.IsValid() || expected.HasValue && item.LoadoutId != expected.Value || !CanEdit(item.Loadout)) return false;

        // An old or inconsistent database can link a group into a different profile.
        var owner = item.LoadoutId;
        HashSet<EntityId>? seen = null;
        while (item.HasParent())
        {
            seen ??= [];
            if (!seen.Add(item.Id)) return false;
            item = LoadoutItem.Load(item.Db, item.ParentId);
            if (!item.IsValid() || item.LoadoutId != owner) return false;
        }
        return true;
    }

    // A file inside a library archive is itself a LibraryItem. A direct use of that
    // file must also keep its containers alive. Index links, not every extracted file.
    // IDb snapshots are immutable and the index must not keep a snapshot alive.
    private static readonly ConditionalWeakTable<IDb, ArchiveReferences> References = new();

    private sealed class ArchiveReferences
    {
        internal readonly HashSet<EntityId> Containers = [];
        internal readonly HashSet<EntityId> Descriptors = [];
    }

    private static ArchiveReferences FindReferences(IDb db)
    {
        var result = new ArchiveReferences();
        foreach (var link in LibraryLinkedLoadoutItem.All(db)) AddContainers(link.LibraryItemId.Value);
        // Descriptors are referenced directly, including while setup is pending.
        // They have no LibraryLinkedLoadoutItem. Keep every enclosing archive too.
        if (db.AttributeCache.Has(NexusCollectionLoadoutGroup.LibraryFile.Id))
        {
            foreach (var link in db.Datoms(NexusCollectionLoadoutGroup.LibraryFile))
                if (NexusCollectionLoadoutGroup.LibraryFile.TryGetValue(LoadoutItem.Load(db, link.E), out var id))
                    AddDescriptor(id);
        }
        if (db.AttributeCache.Has(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile.Id))
        {
            foreach (var link in db.Datoms(NexusCollectionBundledLoadoutGroup.CollectionLibraryFile))
                if (NexusCollectionBundledLoadoutGroup.CollectionLibraryFile.TryGetValue(LoadoutItem.Load(db, link.E), out var id))
                    AddDescriptor(id);
        }

        foreach (var document in UpdateDocument.All(db))
        {
            if (document.Key.StartsWith(ReservationPrefix, StringComparison.Ordinal) &&
                ulong.TryParse(document.Key.AsSpan(ReservationPrefix.Length), System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var fileId))
                AddContainers(EntityId.From(fileId));
        }
        return result;

        void AddDescriptor(EntityId id)
        {
            if (result.Descriptors.Add(id)) AddContainers(id);
        }

        void AddContainers(EntityId id)
        {
            var file = LibraryArchiveFileEntry.Load(db, id);
            while (LibraryArchiveFileEntry.Parent.TryGetValue(file, out var parent) && result.Containers.Add(parent))
                file = LibraryArchiveFileEntry.Load(db, parent);
        }
    }

    internal const string ReservationPrefix = "reserved/";
    internal static string ReservationKey(LibraryItemId id) =>
        ReservationPrefix + id.Value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static bool IsReserved(IDb db, LibraryItemId id) =>
        UpdateDocument.FindByKey(db, ReservationKey(id)).Count != 0;

    internal static bool CanEditArchive(this IDb db, LibraryItemId id) => CanUseArchive(db, id, readDescriptor: false);

    private static bool CanUseArchive(IDb db, LibraryItemId id, bool readDescriptor)
    {
        var references = References.GetValue(db, FindReferences);
        if (references.Containers.Contains(id.Value)) return false;
        var services = db.Connection.ServiceProvider;
        HashSet<EntityId>? seen = null;
        while (true)
        {
            // Installing another member may read its own descriptor. It must not
            // turn a descriptor or one of its files into a replaceable archive.
            if (references.Descriptors.Contains(id.Value) && !readDescriptor) return false;
            readDescriptor = false;
            // A reserved local file retains its target after OriginalPath is retracted.
            var local = LocalFile.Load(db, id);
            if (LocalFile.TargetGame.TryGetValue(local, out var game) && !services.HasManagedGame(game)) return false;
            var remote = NexusModsLibraryItem.Load(db, id);
            if (remote.IsValid() && !services.Registration(remote.FileMetadata.Uid.GameId).Managed) return false;
            foreach (var link in LibraryLinkedLoadoutItem.FindByLibraryItem(db, id))
                if (!db.CanEditItem(link.Id)) return false;

            var entry = LibraryArchiveFileEntry.Load(db, id);
            if (!LibraryArchiveFileEntry.Parent.TryGetValue(entry, out var parent)) return true;
            seen ??= [];
            if (!seen.Add(parent) || !LibraryArchive.Load(db, parent).IsValid()) return false;
            id = LibraryItemId.From(parent);
            if (IsReserved(db, id)) return false;
        }
    }

    internal static void RequireWritableArchive(this IDb db, LibraryItemId id)
    {
        if (!db.CanEditArchive(id)) throw new InvalidOperationException(ReadOnly);
    }

    internal static void ProtectArchive(this ITransaction tx, IDb db, LibraryItemId id)
    {
        db.RequireWritableArchive(id);
        tx.Add(new ArchiveGuard(id));
    }

    // Only the reserve service can release or restore a hidden version.
    internal static void RequireAvailableArchive(this IDb db, LibraryItemId id, bool readDescriptor = false)
    {
        if (!LibraryItem.Load(db, id).IsValid() || IsReserved(db, id) || !CanUseArchive(db, id, readDescriptor))
            throw new InvalidOperationException(ReadOnly);
    }

    internal static void ProtectAvailableArchive(this ITransaction tx, IDb db, LibraryItemId id, bool readDescriptor = false)
    {
        db.RequireAvailableArchive(id, readDescriptor);
        tx.Add(new ArchiveGuard(id, available: true, readDescriptor: readDescriptor));
    }

    internal static void ProtectProfile(this ITransaction tx, IDb db, LoadoutId id)
    {
        var profile = db.RequireWritableProfile(id);
        tx.Add(new ProfileGuard(id, profile.InstallationId, profile.Installation.GameId, null));
    }

    internal static void ProtectItem(this ITransaction tx, IDb db, EntityId itemId, LoadoutId? expected = null)
    {
        var item = db.RequireWritableItem(itemId, expected);
        tx.Add(new ProfileGuard(item.LoadoutId, item.Loadout.InstallationId, item.Loadout.Installation.GameId, itemId));
    }

    internal static void ProtectInstallation(this ITransaction tx, IDb db, GameInstallMetadataId id)
    {
        var current = GameInstallMetadata.Load(db, id);
        if (!current.IsValid() || !db.Connection.ServiceProvider.Registration(current.GameId).Managed)
            throw new InvalidOperationException(ReadOnly);
        tx.Add(new InstallationGuard(id, current.GameId));
    }

    private sealed class InstallationGuard(GameInstallMetadataId id, NexusModsGameId game) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            var current = GameInstallMetadata.Load(basis, id);
            if (!current.IsValid() || current.GameId != game || !basis.Connection.ServiceProvider.Registration(game).Managed)
                throw new InvalidOperationException(ReadOnly);
        }
    }

    internal static void ProtectSubtree(this ITransaction tx, IDb db, EntityId root, LoadoutId? expected = null)
    {
        var item = db.RequireWritableItem(root, expected);
        var owner = item.LoadoutId;
        var tree = ReadSubtree(db, item) ?? throw new InvalidOperationException(ReadOnly);
        tx.Add(new SubtreeGuard(root, owner, item.Loadout.InstallationId, item.Loadout.Installation.GameId, tree));
    }

    internal static void RequireWritableSubtree(this IDb db, EntityId root, LoadoutId owner)
    {
        if (!db.CanEditSubtree(root, owner)) throw new InvalidOperationException(ReadOnly);
    }

    internal static bool CanEditSubtree(this IDb db, EntityId root, LoadoutId owner) =>
        db.CanEditItem(root, owner) && ReadSubtree(db, LoadoutItem.Load(db, root)) is not null;

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Edge(EntityId Item, EntityId Parent);

    private static HashSet<Edge>? ReadSubtree(IDb db, LoadoutItem.ReadOnly root)
    {
        var seen = new HashSet<EntityId> { root.Id };
        var edges = new HashSet<Edge>();
        var pending = new Stack<LoadoutItem.ReadOnly>();
        pending.Push(root);
        while (pending.TryPop(out var item))
        {
            edges.Add(new Edge(item.Id, item.HasParent() ? item.ParentId.Value : default));
            if (LoadoutItemGroup.Load(db, item.Id).IsValid())
            {
                foreach (var rank in LoadoutItemGroupPriority.FindByTarget(db, item.Id))
                {
                    if (!rank.IsValid() || rank.LoadoutId != root.LoadoutId) return null;
                    edges.Add(new Edge(rank.Id, item.Id));
                }
            }
            foreach (var child in LoadoutItem.FindByParent(db, item.Id))
            {
                if (!child.IsValid() || child.LoadoutId != root.LoadoutId || !seen.Add(child.Id)) return null;
                pending.Push(child);
            }
        }
        return edges;
    }

    private sealed class SubtreeGuard(EntityId root, LoadoutId owner, GameInstallMetadataId installation,
        NexusModsGameId game, HashSet<Edge> original) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            var item = basis.RequireWritableItem(root, owner);
            if (item.Loadout.InstallationId != installation || item.Loadout.Installation.GameId != game ||
                ReadSubtree(basis, item) is not { } actual || !original.SetEquals(actual))
                throw new InvalidOperationException(ReadOnly);
        }
    }

    private sealed class ProfileGuard(LoadoutId id, GameInstallMetadataId installation, NexusModsGameId game, EntityId? itemId) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            var current = basis.RequireWritableProfile(id);
            if (current.InstallationId != installation || current.Installation.GameId != game) throw new InvalidOperationException(ReadOnly);
            if (itemId is { } item) basis.RequireWritableItem(item, id);
        }
    }

    private sealed class ArchiveGuard(LibraryItemId id, bool available = false, bool readDescriptor = false) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            if (available) basis.RequireAvailableArchive(id, readDescriptor);
            else basis.RequireWritableArchive(id);
        }
    }
}
