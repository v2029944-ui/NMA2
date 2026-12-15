using DynamicData.Kernel;
using JetBrains.Annotations;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Abstractions.NexusWebApi;

[PublicAPI]
public static class NexusModsUrlBuilder
{
    private const string BaseUrl = "https://www.nexusmods.com";
    private const string UsersBaseUrl = "https://users.nexusmods.com";

    public static Uri CreateUri(string baseUrl) => new(baseUrl);
    public static readonly Uri UserSettingsUri = CreateUri(UsersBaseUrl);
    public static Uri GetProfileUri(UserId userId)
    {
        // https://www.nexusmods.com/users/6672467
        var url = $"{BaseUrl}/users/{userId}";
        return CreateUri(url);
    }

    public static Uri GetGameUri(GameDomain gameDomain)
    {
        // https://www.nexusmods.com/games/stardewvalley
        var url = $"{BaseUrl}/games/{gameDomain}";
        return CreateUri(url);
    }

    public static Uri GetModUri(GameDomain gameDomain, ModId modId)
    {
        // https://www.nexusmods.com/stardewvalley/mods/2400
        var url = $"{BaseUrl}/{gameDomain}/mods/{modId}";
        return CreateUri(url);
    }

    public static Uri GetFileDownloadUri(GameDomain gameDomain, ModId modId, FileId fileId, bool useNxmLink)
    {
        // https://www.nexusmods.com/stardewvalley/mods/2400?tab=files&file_id=128328&nmm=0
        // https://www.nexusmods.com/stardewvalley/mods/2400?tab=files&file_id=128328&nmm=1
        var url = $"{BaseUrl}/{gameDomain}/mods/{modId}?tab=files&file_id={fileId}&nmm={Convert.ToInt32(useNxmLink)}";
        return CreateUri(url);
    }

    public static Uri GetBrowseCollectionsUri(GameDomain gameDomain)
    {
        // https://www.nexusmods.com/games/stardewvalley/collections
        // https://www.nexusmods.com/games/cyberpunk2077/collections
        var url = $"{BaseUrl}/games/{gameDomain}/collections";
        return CreateUri(url);
    }

    public static Uri GetCollectionUri(GameDomain gameDomain, CollectionSlug collectionSlug, Optional<RevisionNumber> revisionNumber)
    {
        // https://www.nexusmods.com/games/stardewvalley/collections/tckf0m
        // https://www.nexusmods.com/games/stardewvalley/collections/tckf0m/revisions/80
        var url = $"{BaseUrl}/games/{gameDomain}/collections/{collectionSlug}{(revisionNumber.HasValue ? $"/revisions/{revisionNumber.Value}" : string.Empty)}";
        return CreateUri(url);
    }

    public static Uri GetCollectionBugsUri(GameDomain gameDomain, CollectionSlug collectionSlug, Optional<RevisionNumber> revisionNumber)
    {
        // https://www.nexusmods.com/games/stardewvalley/collections/tckf0m/revisions/80/bugs
        var url = $"{BaseUrl}/games/{gameDomain}/collections/{collectionSlug}{(revisionNumber.HasValue ? $"/revisions/{revisionNumber.Value}" : string.Empty)}/bugs";
        return CreateUri(url);
    }

    public static Uri GetCollectionChangelogUri(GameDomain gameDomain, CollectionSlug collectionSlug, Optional<RevisionNumber> revisionNumber)
    {
        // https://www.nexusmods.com/games/stardewvalley/collections/tckf0m/revisions/80/changelog
        var url = $"{BaseUrl}/games/{gameDomain}/collections/{collectionSlug}{(revisionNumber.HasValue ? $"/revisions/{revisionNumber.Value}" : string.Empty)}/changelog";
        return CreateUri(url);
    }

    public static readonly Uri LearnAboutPremiumUri = CreateUri($"{BaseUrl}/premium");
    public static readonly Uri UpgradeToPremiumUri = CreateUri($"{UsersBaseUrl}/account/billing/premium");
}
