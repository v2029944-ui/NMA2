namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>Zero means disabled. Null means the plugin does not occur in that list.</summary>
public sealed record PluginPosition(string Name, int? Before, int? After, bool Master, ulong? Priority, string Dependencies)
{
    public bool Implicit { get; init; }
    public bool ExternalHeaderRead { get; init; }
    public bool BlocksDeployment { get; init; }
}
