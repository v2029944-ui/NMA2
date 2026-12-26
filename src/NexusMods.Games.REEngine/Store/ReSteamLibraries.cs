using System.Globalization;

namespace NexusMods.Games.REEngine;

internal static class ReSteamLibraries
{
    internal const int MaxLibraries = 64;

    /// <summary>Parse both numbered path strings and numbered objects. Never follow an index recursively.</summary>
    internal static IReadOnlyList<string> Parse(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        var input = new ReSteamText(bytes, "libraryfolders", cancellationToken);
        var slots = new HashSet<uint>();
        var paths = new List<string>();
        while (input.NextKey() is { } key)
        {
            if (!uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var slot))
            {
                if (char.IsAsciiDigit(key[0])) throw new FormatException();
                input.SkipValue();
                continue;
            }
            if (!slots.Add(slot)) throw new InvalidDataException();
            if (slots.Count > MaxLibraries) throw new OverflowException();
            paths.Add(input.IsObject ? ReadFolder(input) : input.ReadText());
        }

        return paths;
    }

    private static string ReadFolder(ReSteamText input)
    {
        input.Open();
        string? path = null;
        while (input.NextKey() is { } key)
        {
            if (!key.Equals("path", StringComparison.OrdinalIgnoreCase))
            {
                input.SkipValue();
                continue;
            }
            if (path != null) throw new InvalidDataException();
            path = input.ReadText();
        }

        return path ?? throw new FormatException();
    }
}
