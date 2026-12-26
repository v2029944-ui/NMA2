using System.Globalization;
using JetBrains.Annotations;
using NexusMods.Abstractions.Games;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.ProxyConsole;

namespace NexusMods.CLI.OptionParsers;

/// <summary>
/// Parses a string into a loadout marker
/// </summary>
[UsedImplicitly]
internal class LoadoutParser(IConnection conn, IOptionParser<IGame> gameParser) : IOptionParser<Loadout.ReadOnly>
{
    public bool TryParse(string input, out Loadout.ReadOnly value, out string error)
    {
        var db = conn.Db;
        error = string.Empty;
        if (EntityId.TryParseFromHex(input, out var parsedId))
        {
            var loadout = Loadout.Load(db, parsedId);
            if (loadout.IsValid())
            {
                return Accept(loadout, out value, out error);
            }
        }

        // An id in the format of: LoadoutId:00000000000000000000000000
        if (input.StartsWith("LoadoutId:") && input.Length == 25)
        {
            var loadout = Loadout.Load(db, EntityId.From(ulong.Parse(input[10..], NumberStyles.HexNumber)));
            if (loadout.IsValid())
            {
                return Accept(loadout, out value, out error);
            }
        }

        // In the format of "<Game>/<ShortName>"
        if (input.Contains("/"))
        {
            var parts = input.Split('/');
            var game = parts[0];
            var shortName = parts[1];

            if (gameParser.TryParse(game, out var gameValue, out _))
            {
                if (Loadout
                    .FindByShortName(db, shortName)
                    .TryGetFirst(l => l.Installation.GameId == gameValue.NexusModsGameId, out var foundLoadout))
                {
                    return Accept(foundLoadout, out value, out error);
                }
            }
        }

        var found = Loadout.FindByName(db, input).ToArray();

        switch (found.Length)
        {
            case 0:
                throw new Exception($"No loadout found with name or id {input}");
            case > 1:
                throw new Exception($"Multiple loadouts found with name {input}");
            case 1:
                return Accept(found[0], out value, out error);
            default:
                throw new Exception($"No loadout found with name {input}");
        }
    }

    private static bool Accept(Loadout.ReadOnly candidate, out Loadout.ReadOnly value, out string error)
    {
        var allowed = candidate.Db.CanEditProfile(candidate.LoadoutId);
        value = allowed ? candidate : default;
        error = allowed ? string.Empty : UiText.GameChangesUnavailable;
        return allowed;
    }
}
