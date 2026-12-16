using JetBrains.Annotations;
using NexusMods.MnemonicDB.Abstractions.Attributes;
using NexusMods.MnemonicDB.Abstractions.Models;

namespace NexusMods.Sdk.Library;

/// <summary>Local update records. A batch and its profile edits commit together.</summary>
[PublicAPI]
public partial class UpdateDocument : IModelDefinition
{
    private const string Namespace = "NMA2.Library.UpdateDocument";
    public static readonly StringAttribute Key = new(Namespace, nameof(Key)) { IsIndexed = true };
    public static readonly StringAttribute Payload = new(Namespace, nameof(Payload));
}
