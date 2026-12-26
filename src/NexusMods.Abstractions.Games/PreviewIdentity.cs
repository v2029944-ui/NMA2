using System.Collections.Immutable;
using System.Globalization;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.NexusModsApi;

namespace NexusMods.Abstractions.Games;

// Only static identities. Resolving a write guard must never run a locator, create
// a managed game or read a preview installation from disk.
internal sealed record PreviewIdentity(GameId Game, NexusModsGameId? Nexus, StoreIdentifiers Stores)
{
    internal bool Matches(GameInstallation installation)
    {
        var game = installation.Game;
        if (game.GameId == Game || game.NexusModsGameId is { HasValue: true } nexus && nexus.Value == Nexus)
            return true;

        var ids = game.StoreIdentifiers;
        return ids.GameId == Game ||
               ids.SteamAppIds.Any(Stores.SteamAppIds.Contains) ||
               ids.GOGProductIds.Any(Stores.GOGProductIds.Contains) ||
               Overlaps(ids.EGSCatalogItemId, Stores.EGSCatalogItemId) ||
               Overlaps(ids.XboxPackageIdentifiers, Stores.XboxPackageIdentifiers) ||
               Overlaps(ids.OriginManifestIds, Stores.OriginManifestIds) ||
               Overlaps(ids.EADesktopSoftwareIds, Stores.EADesktopSoftwareIds) ||
               MatchesProduct(installation.LocatorResult);
    }

    private static bool Overlaps(ImmutableArray<string> source, ImmutableArray<string> reserved)
    {
        foreach (var id in source)
            if (reserved.Contains(id.Trim(), StringComparer.OrdinalIgnoreCase)) return true;
        return false;
    }

    private bool MatchesProduct(GameLocatorResult located)
    {
        // LocatorIds may be build, manifest or DLC identifiers. Only StoreIdentifier
        // is the store's product ID, and only within that store's namespace.
        var id = located.StoreIdentifier.Trim();
        var store = located.Store;
        if (store == GameStore.Steam)
            return uint.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var app) && Stores.SteamAppIds.Contains(app);
        if (store == GameStore.GOG)
            return long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var product) && Stores.GOGProductIds.Contains(product);
        if (store == GameStore.EGS) return Stores.EGSCatalogItemId.Contains(id, StringComparer.OrdinalIgnoreCase);
        if (store == GameStore.XboxGamePass) return Stores.XboxPackageIdentifiers.Contains(id, StringComparer.OrdinalIgnoreCase);
        if (store == GameStore.Origin) return Stores.OriginManifestIds.Contains(id, StringComparer.OrdinalIgnoreCase);
        return store == GameStore.EADesktop && Stores.EADesktopSoftwareIds.Contains(id, StringComparer.OrdinalIgnoreCase);
    }
}
