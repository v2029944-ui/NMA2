using NexusMods.MnemonicDB.Abstractions.Attributes;
using NexusMods.MnemonicDB.Abstractions.Models;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;

namespace NexusMods.Abstractions.Loadouts;

/// <summary>
/// An update to an unmanaged file when the store has no matching manifest.
/// The initial scan stays immutable. This overlay follows the installation,
/// independently of profile history and snapshots.
/// </summary>
public partial class LocalGameChange : IModelDefinition
{
    private const string Namespace = "NMA2.LocalGameChange";
    public static readonly ReferenceAttribute<GameInstallMetadata> Game = new(Namespace, nameof(Game));
    public static readonly GamePathParentAttribute Path = new(Namespace, nameof(Path));
    public static readonly HashAttribute Hash = new(Namespace, nameof(Hash));
    public static readonly SizeAttribute Size = new(Namespace, nameof(Size));
    public static readonly BooleanAttribute Removed = new(Namespace, nameof(Removed));
}
