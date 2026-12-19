using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Abstractions.NexusWebApi;

/// <summary>Reads changelogs without tying consumers to an HTTP client implementation.</summary>
public interface IVersionNotesSource
{
    /// <summary>Returns the published changelog entries grouped by version.</summary>
    Task<IReadOnlyDictionary<string, string[]>> GetVersionNotesAsync(GameDomain domain, ModId mod,
        CancellationToken token);
}
