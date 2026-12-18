using NexusMods.Sdk.Localization;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>The collection is gone or is the last editable collection in its profile.</summary>
public sealed class CollectionRemovalException : InvalidOperationException
{
    public CollectionRemovalException() : base(UiText.CollectionDeleteBlocked) { }
    public CollectionRemovalException(string message) : base(message) { }
    public CollectionRemovalException(string message, Exception innerException) : base(message, innerException) { }
}
