using System.Text.RegularExpressions;
using NLog.Layouts;

namespace NexusMods.Abstractions.Logging;

/// <summary>Applied to the final rendered line, including exception text and nested request details.</summary>
public static partial class LogPrivacy
{
    [GeneratedRegex("""(?i)\b(?:api[-_ ]?key|authorization|access[-_ ]?token|refresh[-_ ]?token|id[-_ ]?token|bearer|client[-_ ]?secret|password|cookie|code_verifier)\b["']?\s*(?:[:=]\s*|\s+)[^\r\n]*""", RegexOptions.NonBacktracking)]
    private static partial Regex Authentication();

    [GeneratedRegex("""(?i)(?:nxm|https?)://[^\s"'?]+\?[^\s"']*""", RegexOptions.NonBacktracking)]
    private static partial Regex Query();

    [GeneratedRegex(@"[A-Za-z0-9_+/=-]{40,}", RegexOptions.NonBacktracking)]
    private static partial Regex OpaqueValue();

    public static string Redact(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Length == 0) return message;
        var sanitized = message.Contains('?', StringComparison.Ordinal) ? Query().Replace(message, "[link]") : message;
        sanitized = Authentication().Replace(sanitized, "[private]");
        return sanitized.Length < 40 ? sanitized : OpaqueValue().Replace(sanitized, "[private]");
    }

    public static Layout LayoutFor(string template)
    {
        var layout = Layout.FromString(template);
        return Layout.FromMethod(entry =>
        {
            var text = Redact(layout.Render(entry));
            // Removing an entire header value can also remove NLog's inline exception.
            // Preserve the type without copying any of that value back into the output.
            var type = entry.Exception?.GetType().Name;
            return type is null || text.Contains(type, StringComparison.Ordinal) ? text : $"{text} [{Redact(type)}]";
        });
    }
}
