using System.Globalization;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.NexusModsApi;
using NuGet.Versioning;

namespace NexusMods.App.UI.Workbench;

internal sealed record PageFile(EntityId Id, string Name, string Version, long? Bytes, uint Number)
{
    public override string ToString() => $"{Name}   ·   {Version}   ·   #{Number}" +
        (Bytes.HasValue ? $"   ·   {ArchiveRow.FormatSize(Bytes.Value)}" : "");
}

internal sealed record PageLookup(string Name, string Domain, uint Number, PageFile[] Files);
internal sealed record VersionNotes(string Version, string Text);

internal sealed partial class VersionCatalog
{
    private static ModRelease ApplyManualLink(IDb db, ModRelease file)
    {
        if (file.ManualMetadata is not { } id || file.PageId.HasValue) return file;
        var remote = NexusModsFileMetadata.Load(db, EntityId.From(id));
        if (!remote.IsValid() || !remote.ModPage.IsValid()) return file;
        var page = remote.ModPage;
        var info = ModDetails.FromPage(page.Id.ToString(), page.Name, remote.Name, remote.Version);
        return file with
        {
            Info = info with { Pictures = file.Info.Pictures }, Linked = info, PageId = page.Id, MetadataId = remote.Id,
            ManualFileNumber = remote.Uid.FileId.Value,
            Collection = file.Collection || CollectionDownloadNexusMods.FindByFileUid(db, remote.Uid).Any(),
        };
    }

    internal static uint ParsePageNumber(string input, string domain)
    {
        var text = input.Trim();
        if (Uri.TryCreate(text, UriKind.Absolute, out var url))
        {
            var parts = url.AbsolutePath.Trim('/').Split('/');
            if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length > 0 ||
                url.IdnHost is not ("www.nexusmods.com" or "nexusmods.com") || parts.Length != 3 ||
                !parts[0].Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                !parts[1].Equals("mods", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use a mod page for the selected game");
            text = parts[2];
        }
        if (!uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0)
            throw new ArgumentException("Invalid page ID");
        return id;
    }

    internal async Task<PageLookup> LookupAsync(LoadoutId profile, string input, CancellationToken token)
    {
        var game = Loadout.Load(_conn.Db, profile).Game;
        if (!game.NexusModsGameId.HasValue) throw new InvalidOperationException("Unsupported game");
        var nexus = game.NexusModsGameId.Value;
        var domain = services.GetRequiredService<IGameDomainToGameIdMappingCache>()[nexus];
        var id = ParsePageNumber(input, domain.Value);
        var uid = new ModUid(ModId.From(id), nexus);
        var page = NexusModsModPageMetadata.FindByUid(_conn.Db, uid).FirstOrDefault(p => p.Uid == uid);
        if (page.Id == default(EntityId))
        {
            if (!SignedIn) throw new UnauthorizedAccessException();
            page = await services.GetRequiredService<NexusModsLibrary>().GetOrAddModPage(uid.ModId, nexus, token);
        }
        if (!page.IsValid() || page.Uid != uid) throw new InvalidDataException();
        var files = page.Files.Where(f => f.IsValid() && !string.IsNullOrWhiteSpace(f.Version))
            .OrderByDescending(f => f.UploadedAt)
            .Select(f => new PageFile(f.Id, f.Name, f.Version, f.Size.HasValue ? (long)f.Size.Value.Value : null,
                f.Uid.FileId.Value)).ToArray();
        return new PageLookup(page.Name, domain.Value, id, files);
    }

    internal Task BindPageAsync(ModRelease file, LoadoutId profile, PageFile? selected) =>
        SetFileRuleAsync(file, rule =>
        {
            var db = _conn.Db;
            if (!LocalFile.Load(db, file.Id).IsValid()) throw new InvalidOperationException("Not a local archive");
            if (selected == null) return rule with { Metadata = null };
            var game = Loadout.Load(db, profile).Game;
            var remote = NexusModsFileMetadata.Load(db, selected.Id);
            if ((file.TargetGame.HasValue && file.TargetGame != game.GameId) ||
                !remote.IsValid() || !remote.ModPage.IsValid() || remote.Uid.GameId != game.NexusModsGameId ||
                remote.Uid.FileId.Value != selected.Number || remote.Name != selected.Name || remote.Version != selected.Version ||
                References(db, file.Id).Any(u => u.Game != game.GameId))
                throw new InvalidOperationException("Incorrect page or game");
            return rule with { Metadata = selected.Id.Value };
        });

    private readonly System.Collections.Concurrent.ConcurrentDictionary<EntityId, (DateTimeOffset At, VersionNotes[] Notes)> _notes = new();

    internal async Task<VersionNotes[]> NotesAsync(ModRelease file, CancellationToken token)
    {
        if (file.PageId is not { } id) return [];
        if (!SignedIn) throw new UnauthorizedAccessException();
        if (_notes.TryGetValue(id, out var cached) && cached.At > DateTimeOffset.UtcNow.AddMinutes(-10))
            return cached.Notes;
        var page = NexusModsModPageMetadata.Load(_conn.Db, id);
        if (!page.IsValid()) return [];
        var api = (NexusApiClient)services.GetRequiredService<INexusApiClient>();
        var values = await api.GetVersionNotesAsync(page.GameDomain, page.Uid.ModId, token);
        var notes = values.Where(x => !string.IsNullOrWhiteSpace(x.Key) && x.Value is { Length: > 0 })
            .OrderByDescending(x => NuGetVersion.TryParse(x.Key.TrimStart('v','V'), out var v) ? v : null)
            .Take(150).Select(x => new VersionNotes(x.Key[..Math.Min(120, x.Key.Length)],
                string.Join("\n", x.Value.Where(v => !string.IsNullOrWhiteSpace(v)).Take(80)
                    .Select(v => "•  " + WebUtility.HtmlDecode(v[..Math.Min(v.Length, 3000)].Trim())))))
            .Where(x => x.Text.Length > 0).ToArray();
        if (_notes.Count >= 16) _notes.Clear();
        _notes[id] = (DateTimeOffset.UtcNow, notes);
        return notes;
    }
}
