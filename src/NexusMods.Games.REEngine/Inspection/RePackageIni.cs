using System.Buffers;
using System.Text;
using System.Text.Unicode;
using static NexusMods.Games.REEngine.RePackageIssueCode;
using static NexusMods.Games.REEngine.RePackageSeverity;

namespace NexusMods.Games.REEngine;

/// <summary>Only a flat set of display fields. Unknown syntax cannot select files, execute or generate links.</summary>
internal sealed class RePackageIni(RePackageEntry file, List<RePackageIssue> issues)
{
    private const long MaxImageBytes = 8L << 20;
    private static readonly SearchValues<char> VariableName = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_");
    private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);
    private bool _uncertain;

    internal static RePackageMetadata Inspect(List<RePackagePart> parts, List<RePackageIssue> issues, CancellationToken token)
    {
        var descriptions = parts.Where(p => !p.IsDirectory && p.Name is { } name &&
            RePackageNames.Leaf(name).Equals("modinfo.ini", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (descriptions.Length == 0) return new RePackageMetadata();
        var first = descriptions[0];
        if (descriptions.Length > 1 || first.Role != RePackageRole.Metadata)
        {
            issues.Add(new RePackageIssue(Ambiguous, PreviewOnly, first.Entry, descriptions.ElementAtOrDefault(1)?.Entry));
            return new RePackageMetadata();
        }

        if (first.Description is null) return new RePackageMetadata();
        var ini = new RePackageIni(first.Entry, issues);
        ini.Parse(first.Description, token);
        return ini.Metadata(parts);
    }

    private void Parse(ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        foreach (var range in bytes.Split((byte)'\n'))
        {
            token.ThrowIfCancellationRequested();
            var line = bytes[range];
            if (!line.IsEmpty && line[^1] == '\r') line = line[..^1];
            line = line.Trim(" \t"u8);
            if (line.Contains((byte)'\r') || line.Contains((byte)0) ||
                line.IndexOf("\u0085"u8) >= 0 || line.IndexOf("\u2028"u8) >= 0 || line.IndexOf("\u2029"u8) >= 0)
            {
                Report(UnsupportedMetadata, PreviewOnly);
                continue;
            }

            if (line.IsEmpty || line[0] == ';' || line.StartsWith("# "u8)) continue;
            var split = line.IndexOf((byte)'=');
            if (split < 1 || !Ascii.IsValid(line[..split]))
            {
                Report(UnsupportedMetadata, PreviewOnly);
                continue;
            }

            var key = Encoding.ASCII.GetString(line[..split].Trim(" \t"u8)).ToUpperInvariant();
            if (key is not ("NAME" or "AUTHOR" or "VERSION" or "DESCRIPTION" or "HOMEPAGE" or "SCREENSHOT"))
            {
                Report(UnsupportedMetadata, PreviewOnly);
                continue;
            }

            if (!_values.TryAdd(key, value: null))
            {
                _values[key] = null;
                Report(Ambiguous, PreviewOnly);
                continue;
            }

            var raw = line[(split + 1)..].Trim(" \t"u8);
            if (!Utf8.IsValid(raw))
            {
                Report(InvalidDescription, Warning);
                continue;
            }

            var value = Encoding.UTF8.GetString(raw);
            if (value.Any(char.IsControl) || RePackageNames.HasHiddenText(value))
            {
                Report(InvalidDescription, Warning);
                continue;
            }

            if (HasExpansion(value, homepage: key.Equals("HOMEPAGE", StringComparison.Ordinal)))
            {
                Report(UnsupportedMetadata, PreviewOnly);
                continue;
            }

            if (value.Length != 0) _values[key] = value;
        }
    }

    private static bool HasExpansion(string value, bool homepage)
    {
        if (value.Contains("${", StringComparison.Ordinal) || value.Contains("$(", StringComparison.Ordinal) ||
            value.Contains("{{", StringComparison.Ordinal) || value.Contains("<%", StringComparison.Ordinal))
        {
            return true;
        }

        // A well-formed URI can contain runs of escaped UTF-8 bytes such as %D0%9C.
        // The scheme, authority and credentials are checked separately before exposing a link.
        if (homepage && Uri.IsWellFormedUriString(value, UriKind.Absolute)) return false;
        var input = value.AsSpan();
        while (input.IndexOf('%') is var start && start >= 0)
        {
            input = input[(start + 1)..];
            var end = input.IndexOf('%');
            if (end < 0) break;
            if (end != 0 && (char.IsAsciiLetter(input[0]) || input[0] == '_') &&
                input[..end].IndexOfAnyExcept(VariableName) < 0)
            {
                return true;
            }
        }

        return false;
    }

    private RePackageMetadata Metadata(List<RePackagePart> parts) => new()
    {
        Name = _values.GetValueOrDefault("name"),
        Author = _values.GetValueOrDefault("author"),
        Version = _values.GetValueOrDefault("version"),
        Description = _values.GetValueOrDefault("description"),
        Homepage = !_uncertain && _values.GetValueOrDefault("homepage") is { } url ? Homepage(url) : null,
        Cover = !_uncertain && _values.GetValueOrDefault("screenshot") is { } path ? Cover(parts, path) : null,
    };

    private Uri? Homepage(string url)
    {
        const string prefix = "https://";
        if (url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !url.Any(char.IsWhiteSpace) &&
            !url.Contains('\\', StringComparison.Ordinal) && Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri.IsWellFormedOriginalString() && uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(uri.Host) && uri.UserInfo.Length == 0)
        {
            var host = url.AsSpan(prefix.Length);
            var end = host.IndexOfAny('/', '?', '#');
            if (end >= 0) host = host[..end];
            if (!host.Contains('@') && !host.Contains('%')) return uri;
        }

        Report(InvalidHomepage, Warning);
        return null;
    }

    private RePackageEntry? Cover(List<RePackagePart> parts, string reference)
    {
        if (RePackageNames.Relative(reference) is { } path &&
            (RePackageNames.HasExtension(path, ".png") || RePackageNames.HasExtension(path, ".jpg") ||
             RePackageNames.HasExtension(path, ".jpeg")))
        {
            var key = RePackageNames.Key(path);
            var matches = parts.Where(p => p.Relative is { } name &&
                RePackageNames.Key(name).Equals(key, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches is [var cover] && cover.Entry.Flags == ReEntryTraits.None &&
                !issues.Exists(i => i.Severity == Blocked && (ReferenceEquals(i.Entry, cover.Entry) || ReferenceEquals(i.Other, cover.Entry))))
            {
                cover.Role = RePackageRole.Metadata;
                if (cover.Entry.Size is > 0 and <= MaxImageBytes && cover.Source.ReadCoverAsync != null &&
                    !issues.Exists(i => i.Code is UnsafePath or Duplicate or ArchiveIncomplete or ArchiveLimit))
                {
                    return cover.Source;
                }
            }
        }

        Report(InvalidCover, Warning);
        return null;
    }

    private void Report(string code, RePackageSeverity severity)
    {
        if (severity != Warning) _uncertain = true;
        if (_reported.Add(code)) issues.Add(new RePackageIssue(code, severity, file));
    }
}
