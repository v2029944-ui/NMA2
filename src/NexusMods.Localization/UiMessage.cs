using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace NexusMods.Sdk.Localization;

/// <summary>Format translated templates using the user's current number and date formats.</summary>
public static class UiMessage
{
    // Keys are resource templates, never file names or rendered messages. Switching language
    // selects the new template even if a previous translation of the same key was parsed.
    private static readonly ConcurrentDictionary<string, CompositeFormat> Templates = new(StringComparer.Ordinal);

    /// <summary>Format a trusted translation template with the user's current culture.</summary>
    public static string Format(string template, params object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(arguments);
        return string.Format(CultureInfo.CurrentCulture, Templates.GetOrAdd(template, static key => CompositeFormat.Parse(key)), arguments);
    }
}
