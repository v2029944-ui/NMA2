using NexusMods.Paths;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>Transfer a layout between profiles with matching local mod content. Never deploys files.</summary>
public interface IPortableProfiles
{
    Task ExportAsync(LoadoutId source, AbsolutePath destination, CancellationToken token);
    ProfileFilePreview Preview(LoadoutId baseProfile, AbsolutePath file, CancellationToken token);
    Task<LoadoutId> ImportAsync(LoadoutId baseProfile, AbsolutePath file, ProfileFilePreview preview, string name, CancellationToken token);
}
