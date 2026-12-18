using NexusMods.Sdk.Loadouts;

namespace NexusMods.App.UI.Workbench;

public sealed class SelectionChangedException : InvalidOperationException
{
    public SelectionChangedException() : base("The confirmed selection is out of date") { }
    public SelectionChangedException(string message) : base(message) { }
    public SelectionChangedException(string message, Exception innerException) : base(message, innerException) { }
}
