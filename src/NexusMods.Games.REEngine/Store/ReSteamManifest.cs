using System.Collections.Immutable;
using System.Globalization;

namespace NexusMods.Games.REEngine;

/// <summary>The fields needed from one AppState, deliberately excluding owners, launch arguments and names.</summary>
internal sealed record ReSteamManifest(uint AppId, string Folder, uint? BuildId, ImmutableArray<ulong> Depots, bool Installed)
{
    internal static ReSteamManifest Parse(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        const uint fullyInstalled = 4;
        var input = new ReSteamText(bytes, "AppState", cancellationToken);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        uint? id = null;
        string? directory = null;
        uint? build = null;
        uint? state = null;
        ImmutableArray<ulong> depots = [];
        while (input.NextKey() is { } key)
        {
            var field = key.ToUpperInvariant();
            if (!keys.Add(field)) throw new InvalidDataException();
            switch (field)
            {
                case "APPID":
                    id = Positive(input.ReadText());
                    break;
                case "INSTALLDIR":
                    directory = input.ReadText();
                    break;
                case "BUILDID":
                    build = Positive(input.ReadText());
                    break;
                case "STATEFLAGS":
                    if (!uint.TryParse(input.ReadText(), NumberStyles.None, CultureInfo.InvariantCulture, out var flags))
                        throw new FormatException();
                    state = flags;
                    break;
                case "INSTALLEDDEPOTS":
                    depots = ReadDepots(input);
                    break;
                default:
                    input.SkipValue();
                    break;
            }
        }

        if (id is null || directory is null) throw new FormatException();
        return new ReSteamManifest(id.Value, directory, build, depots, state == fullyInstalled);
    }

    private static uint Positive(string text)
    {
        if (!uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id == 0)
            throw new FormatException();
        return id;
    }

    private static ImmutableArray<ulong> ReadDepots(ReSteamText input)
    {
        input.Open();
        var ids = new HashSet<uint>();
        var manifests = new SortedSet<ulong>();
        while (input.NextKey() is { } depot)
        {
            if (!ids.Add(Positive(depot))) throw new InvalidDataException();
            input.Open();
            ulong manifest = 0;
            while (input.NextKey() is { } field)
            {
                if (!field.Equals("manifest", StringComparison.OrdinalIgnoreCase))
                {
                    input.SkipValue();
                    continue;
                }
                if (manifest != 0) throw new InvalidDataException();
                if (!ulong.TryParse(input.ReadText(), NumberStyles.None, CultureInfo.InvariantCulture, out manifest) || manifest == 0)
                    throw new FormatException();
            }
            if (manifest == 0) throw new FormatException();
            manifests.Add(manifest);
        }

        return [.. manifests];
    }
}
