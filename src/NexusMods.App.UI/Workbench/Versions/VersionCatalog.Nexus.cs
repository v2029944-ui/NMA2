using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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

namespace NexusMods.App.UI.Workbench;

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
            Linked = info, PageId = page.Id, MetadataId = match.Id,
            Collection = file.Collection || CollectionDownloadNexusMods.FindByFileUid(page.Db, match.Uid).Any(),
        };
    }

    private static ModRelease RecheckLink(IDb db, ModRelease latest, ModRelease confirmed)
    {
        if (confirmed.Linked == null || confirmed.PageId is not { } page) return latest;
        return MatchPage(latest, NexusModsModPageMetadata.Load(db, page));
    }

    private void AddLinkedUpdates(IDb db, IEnumerable<ModRelease> releases,
        IDictionary<EntityId, NexusModsFileMetadata.ReadOnly> updates)
    {
        var filters = services.GetRequiredService<IModUpdateFilterService>();
        foreach (var file in releases)
        {
            if (file.Linked == null || file.MetadataId is not { } metadata || updates.ContainsKey(metadata)) continue;
            var current = NexusModsFileMetadata.Load(db, metadata);
            var alternatives = RunUpdateCheck.GetNewerFilesForExistingFile(current)
                .Where(candidate => candidate.IsValid()).ToArray();
            if (alternatives.Length == 0) continue;
            var result = filters.SelectMod(new ModUpdateOnPage(current, alternatives));
            if (result is { NewerFiles.Length: > 0 } selected) updates[metadata] = selected.NewestFile;
        }
    }

    private static bool UsableDownload(ModRelease file, NexusModsFileMetadata.ReadOnly remote)
    {
        if (file.PageId != remote.ModPageId.Value || file.MetadataId == remote.Id) return false;
        var target = ModDetails.FromPage(remote.ModPage.Id.ToString(), remote.ModPage.Name, remote.Name, remote.Version);
        var current = file.Linked ?? file.Info;
        // A more recent upload can still be a downgrade, a beta, or another variant.
        if (target.Number is { IsPrerelease: true }) return false;
        if (current.Number != null && target.Number != null) return target.NewerThan(current);
        return current.Family == target.Family && !string.IsNullOrWhiteSpace(target.Version) &&
               !string.Equals(target.Version, current.Version, StringComparison.OrdinalIgnoreCase);
    }

    internal Uri? PageUri(ModRelease file, LoadoutId? profile)
    {
        if (file.PageId is { } id)
        {
            var page = NexusModsModPageMetadata.Load(_conn.Db, id);
            return page.IsValid() ? NexusModsUrlBuilder.GetModUri(page.GameDomain, page.Uid.ModId) : null;
        }
        if (!profile.HasValue || !file.IsInstalled(profile) || ModDetails.PageNumber(file.FileName) is not { } number) return null;
        var game = Loadout.Load(_conn.Db, profile.Value).InstallationInstance.Game.NexusModsGameId;
        if (!game.HasValue) return null;
        var domain = services.GetRequiredService<IGameDomainToGameIdMappingCache>().GetDomain(game.Value);
        return NexusModsUrlBuilder.GetModUri(domain, ModId.From(number));
    }

    public void OpenPage(Uri uri) => services.GetRequiredService<IOSInterop>().OpenUri(uri);

    public async Task<CacheUpdaterResultStatus> CheckOnlineAsync(LoadoutId? profile, CancellationToken token)
    {
        if (!SignedIn) return CacheUpdaterResultStatus.NotLoggedIn;
        if (profile.HasValue &&
            Loadout.Load(_conn.Db, profile.Value).InstallationInstance.Game.NexusModsGameId is { HasValue: true } game)
        {
            // Only an explicit check contacts the service for local files. Send page/game IDs
            // of installed items, never local paths, filenames, hashes or unrelated archives.
            var installed = await Task.Run(() => ReadAsync(profile, token), token);
            var unlinked = installed.Select(x => x.File)
                .Where(x => x.PageId == null && x.IsInstalled(profile) && x.Info.Number != null && x.Info.Family.Length > 0)
                .Select(x => ModDetails.PageNumber(x.FileName)).OfType<uint>().Distinct();
            var nexus = services.GetRequiredService<NexusModsLibrary>();
            foreach (var page in unlinked)
            {
                token.ThrowIfCancellationRequested();
                try { await nexus.GetOrAddModPage(ModId.From(page), game.Value, token); }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    services.GetRequiredService<ILogger<VersionCatalog>>().LogWarning(ex, "Nexus page lookup failed");
                    // Do not keep issuing lookups when the connection or service is unavailable.
                    throw;
                }
            }
        }
        var result = await _updates.CheckAndUpdateModPages(token, notify: true, throttle: true);
        return result.ResultStatus;
    }
}
