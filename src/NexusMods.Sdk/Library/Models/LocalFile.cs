using JetBrains.Annotations;
using NexusMods.Sdk.Games;
using NexusMods.MnemonicDB.Abstractions.Attributes;
using NexusMods.MnemonicDB.Abstractions.Models;

namespace NexusMods.Sdk.Library;

/// <summary>
/// Represents a local file in the library.
/// </summary>
[PublicAPI]
[Include<LibraryFile>]
public partial class LocalFile : IModelDefinition
{
    private const string Namespace = "NexusMods.Library.LocalFile";

    /// <summary>
    /// The original path from where the local file originated from.
    /// </summary>
    public static readonly StringAttribute OriginalPath = new(Namespace, nameof(OriginalPath));

    /// <summary>Game selected at import. Files added without a game remain unassigned.</summary>
    public static readonly GameIdAttribute TargetGame = new(Namespace, nameof(TargetGame)) { IsOptional = true };
}
