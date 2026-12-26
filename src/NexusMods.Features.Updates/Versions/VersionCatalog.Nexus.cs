using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Sdk;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.ModUpdates;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Networking.NexusWebApi.UpdateFilters;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Features.Updates;

internal sealed partial class VersionCatalog
{
    // A local archive stays a local archive. A match against cached site data only contributes
    // a cover and a version candidate. No changes to its game, original path or library ID.
    private static ModRelease MatchPage(IDb db, ModRelease file, NexusModsGameId game)
    {
        if (file.PageId.HasValue || ModDetails.PageNumber(file.FileName) is not { } id) return file;
        var uid = new ModUid(ModId.From(id), game);
        foreach (var page in NexusModsModPageMetadata.FindByUid(db, uid))
            if (page.Uid == uid) return MatchPage(file, page);
        return file;
    }

    private static ModRelease MatchPage(ModRelease file, NexusModsModPageMetadata.ReadOnly page)
    {
        if (!page.IsValid() || file.PageId.HasValue || file.Info.Number == null || file.Info.Family.Length == 0) return file;
        var matches = page.Files.Where(f => f.IsValid() && f.Size.HasValue &&
            ModDetails.MatchesDownload(file.FileName, file.Bytes, page.Uid.ModId.Value,
                f.Name, f.Version, (long)f.Size.Value.Value)).Take(2).ToArray();
        if (matches.Length != 1) return file;
        var match = matches[0];
        var info = ModDetails.FromPage(page.Id.ToString(), page.Name, match.Name, match.Version);
        if (info.Number != file.Info.Number) return file;
        return file with
        {
            Linked = info,
            PageId = page.Id,
            MetadataId = match.Id,
            Withdrawn = match.Unavailable == true,
            Collection = file.Collection || CollectionDownloadNexusMods.FindByFileUid(page.Db, match.Uid).Count > 0,
        };
    }

    private static ModRelease RecheckLink(IDb db, ModRelease latest, ModRelease confirmed)
    {
        if (confirmed.Linked == null || confirmed.PageId is not { } page) return latest;
        return MatchPage(latest, NexusModsModPageMetadata.Load(db, page));
    }

    private void AddLinkedUpdates(IDb db, IEnumerable<ModRelease> releases,
        Dictionary<EntityId, NexusModsFileMetadata.ReadOnly> updates)
    {
        var filters = services.GetRequiredService<IModUpdateFilterService>();
        foreach (var file in releases)
        {
            if (file.MetadataId is not { } metadata || updates.ContainsKey(metadata)) continue;
            var current = NexusModsFileMetadata.Load(db, metadata);
            var alternatives = RunUpdateCheck.GetNewerFilesForExistingFile(current)
                .Where(candidate => candidate.IsValid()).ToArray();
            if (alternatives.Length == 0) continue;
            var result = filters.SelectMod(new ModUpdateOnPage(current, alternatives));
            if (result is { NewerFiles.Length: > 0 } selected) updates[metadata] = selected.NewestFile;
        }
    }

    public Uri? PageUri(ModRelease file, LoadoutId? profile)
    {
        if (file.PageId is { } id)
        {
            var page = NexusModsModPageMetadata.Load(connection.Db, id);
            return page.IsValid() ? NexusModsUrlBuilder.GetModUri(page.GameDomain, page.Uid.ModId) : null;
        }
        if (!profile.HasValue || !file.IsInstalled(profile) || ModDetails.PageNumber(file.FileName) is not { } number) return null;
        var db = connection.Db;
        if (!db.CanEditProfile(profile.Value)) return null;
        var game = Loadout.Load(db, profile.Value).Installation.GameId;
        var domain = services.GetRequiredService<IGameDomainToGameIdMappingCache>().GetDomain(game);
        return NexusModsUrlBuilder.GetModUri(domain, ModId.From(number));
    }

    public void OpenPage(Uri uri) => services.GetRequiredService<IOSInterop>().OpenUri(uri);

    internal static HashSet<(uint Page, NexusModsGameId Game)> LocalPageLookups(
        IDb db, IEnumerable<ModChoice> items, NexusModsGameId? scope)
    {
        var lookups = new HashSet<(uint Page, NexusModsGameId Game)>();
        foreach (var choice in items)
        {
            var row = choice.File;
            if (row.IsReadOnly || row.PageId.HasValue || row.Info.Number == null || row.Info.Family.Length == 0 ||
                ModDetails.PageNumber(row.FileName) is not { } page || !db.CanEditArchive(row.Id)) continue;

            foreach (var use in row.Uses)
            {
                if (use.Kind != LoadoutKind.Default || !db.CanEditItem(use.Group.Value, use.Profile)) continue;
                var link = LibraryLinkedLoadoutItem.Load(db, use.Group);
                if (!link.IsValid() || link.LibraryItemId != row.Id) continue;
                var loadout = Loadout.Load(db, use.Profile);
                if (loadout.LoadoutKind != LoadoutKind.Default) continue;
                var game = loadout.Installation.GameId;
                if (scope.HasValue && game != scope.Value) continue;
                lookups.Add((page, game));
            }
        }
        return lookups;
    }

    private readonly SemaphoreSlim _checkGate = new(1, 1);

    public async Task<(CacheUpdaterResultStatus Status, int Missing)> CheckOnlineAsync(LoadoutId? profile, CancellationToken token)
    {
        if (!SignedIn) return (CacheUpdaterResultStatus.NotLoggedIn, 0);
        if (!await _checkGate.WaitAsync(0, token).ConfigureAwait(false)) return (CacheUpdaterResultStatus.Throttled, 0);
        try
        {
            // Background checks cover all profiles once per page and game. Only IDs go to Nexus.
            var items = await Task.Run(() => ReadAsync(profile, token), token).ConfigureAwait(false);
            var db = connection.Db;
            if (profile.HasValue && !db.CanEditProfile(profile.Value)) throw new SelectionChangedException();
            NexusModsGameId? scope = profile.HasValue ? Loadout.Load(db, profile.Value).Installation.GameId : null;
            var missing = 0;
            var lookups = LocalPageLookups(db, items, scope);

            var nexus = services.GetRequiredService<NexusModsLibrary>();
            foreach (var (page, game) in lookups)
            {
                token.ThrowIfCancellationRequested();
                if (!SignedIn) return (CacheUpdaterResultStatus.NotLoggedIn, 0);
                try { await nexus.GetOrAddModPage(ModId.From(page), game, token).ConfigureAwait(false); }
                catch (HttpRequestException e) when (e.StatusCode is System.Net.HttpStatusCode.NotFound
                                                       or System.Net.HttpStatusCode.Gone or System.Net.HttpStatusCode.Forbidden)
                {
                    // A hidden page must not prevent checking unrelated mods.
                    missing++;
                }
                catch (InvalidDataException) { missing++; }
            }
            var result = await _updates.CheckAndUpdateModPages(token, notify: true, throttle: true, game: scope).ConfigureAwait(false);
            return (result.ResultStatus, missing);
        }
        finally { _checkGate.Release(); }
    }
}
