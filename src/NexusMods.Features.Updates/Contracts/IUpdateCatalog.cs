using NexusMods.Sdk.Library;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Networking.ModUpdates;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

/// <summary>One connection owns one catalog and transaction lock across tabs and background checks.</summary>
internal interface IUpdateCatalog : IUpdatePlanner, IUpdateQueue, IUpdateHistory
{
    ModDetails DisplayDetails(LibraryFile.ReadOnly file, out bool complete);
    Task<ModDetails> ReadDetailsAsync(LibraryFile.ReadOnly file, CancellationToken token);
    Task<PageLookup> LookupAsync(LoadoutId profile, string input, CancellationToken token);
    Task BindPageAsync(ModRelease file, LoadoutId profile, PageFile? selected);
    Task<VersionNotes[]> NotesAsync(ModRelease file, CancellationToken token);
    Uri? PageUri(ModRelease file, LoadoutId? profile);
    void OpenPage(Uri uri);
    Task<ModRelease[]> AddArchivesAsync(string[] paths, CancellationToken token, IProgress<int>? progress = null,
        ReviewReport? reviewed = null, NexusModsFileMetadata.ReadOnly? expected = null, LoadoutId? profile = null);
}
