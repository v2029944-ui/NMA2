using JetBrains.Annotations;
using NexusMods.Abstractions.Loadouts.Attributes;
using NexusMods.MnemonicDB.Abstractions.Attributes;
using NexusMods.MnemonicDB.Abstractions.Models;
using NexusMods.Sdk;
using NexusMods.Sdk.Loadouts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.MnemonicAttributes;
using OneOf;

namespace NexusMods.Abstractions.Loadouts;

/// <summary>
/// Represents a sorting of some sortable items in this Loadout.
/// A Game (and subsequently a Loadout) can have multiple SortOrders of different types of sortable items.
/// </summary>
[PublicAPI]
public partial class SortOrder : IModelDefinition
{
    private const string Namespace = "NexusMods.Loadouts.SortOrder";
    
    /// <summary>
    /// The Loadout that this SortOrder is associated with.
    /// </summary>
    public static readonly ReferenceAttribute<Loadout> Loadout = new(Namespace, nameof(Loadout))
    {
        IsIndexed = true,
    };
    
    // Older profiles used a packed UInt128. MnemonicDB does not remap its embedded ID
    // when copying a profile. New orders use the loadout reference plus an optional
    // collection reference so both parents are resolved in the same transaction.
    public static readonly LoadoutOrCollectionAttribute LegacyParent = new(Namespace, "ParentEntity")
    {
        IsIndexed = true,
        IsOptional = true,
    };

    public static readonly ReferenceAttribute<CollectionGroup> OwnerCollection = new(Namespace, nameof(OwnerCollection))
    {
        IsIndexed = true,
        IsOptional = true,
    };

    public partial struct ReadOnly
    {
        public OneOf<LoadoutId, CollectionGroupId> ParentEntity
        {
            get
            {
                if (SortOrder.OwnerCollection.TryGetValue(this, out var owner)) return CollectionGroupId.From(owner);
                if (SortOrder.LegacyParent.TryGetValue(this, out var legacy) && legacy.IsT1) return legacy;
                return LoadoutId;
            }
        }
    }

    public static IEnumerable<ReadOnly> FindByParentEntity(IDb db, OneOf<LoadoutId, CollectionGroupId> parent)
    {
        if (parent.IsT0) return FindByLoadout(db, parent.AsT0).Where(x => x.ParentEntity.IsT0);
        return FindByOwnerCollection(db, parent.AsT1)
            .Concat(FindByLegacyParent(db, parent))
            .DistinctBy(x => x.Id);
    }

    /// <summary>
    /// Static Guid id of this sort order type, to distinguish it from other sort orders types used by the game.
    /// E.g. RedMod Load Order and .archive load order will have two different SortOrderTypeIds. 
    /// </summary>
    public static readonly GuidAttribute SortOrderTypeId = new(Namespace, nameof(SortOrderTypeId));
}
