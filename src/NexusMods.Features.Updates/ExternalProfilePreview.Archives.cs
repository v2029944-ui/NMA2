using System.Globalization;
using System.Security.Cryptography;

namespace NexusMods.Features.Updates;

internal sealed partial class ExternalProfilePreview
{
    internal sealed record Origin(string Game, uint ModId, uint FileId);
    internal sealed record Archive(Origin Origin, string Name, long Size, long Modified);

    private Dictionary<Origin, List<Archive>>? _downloads;

    // MO2 defaults to Nexus when the repository field is absent. An explicit
    // other repository, a paused/failed transfer or a hidden file needs review.
    private static Origin? Identify(Dictionary<string, string> fields, bool installed)
    {
        if (!string.Equals(fields.GetValueOrDefault("repository", "Nexus"), "Nexus", StringComparison.OrdinalIgnoreCase))
            return null;
        if (fields.GetValueOrDefault("gameName") is not { } game || string.IsNullOrWhiteSpace(game)) return null;
        var prefix = installed ? "files/1\\" : "";
        if (!uint.TryParse(fields.GetValueOrDefault(prefix + "modid"), NumberStyles.None, CultureInfo.InvariantCulture, out var mod) || mod == 0 ||
            !uint.TryParse(fields.GetValueOrDefault(prefix + "fileid"), NumberStyles.None, CultureInfo.InvariantCulture, out var file) || file == 0)
            return null;
        if (installed)
        {
            if (!string.Equals(fields.GetValueOrDefault("files/size"), "1", StringComparison.Ordinal) ||
                !string.Equals(fields.GetValueOrDefault("modid"), fields.GetValueOrDefault(prefix + "modid"), StringComparison.Ordinal) ||
                fields.TryGetValue("fileid", out var declared) &&
                !string.Equals(declared, fields.GetValueOrDefault(prefix + "fileid"), StringComparison.Ordinal))
                return null;
        }
        else if (Unavailable(fields)) return null;
        return new Origin(game.ToUpperInvariant(), mod, file);
    }

    private static bool Unavailable(Dictionary<string, string> fields)
    {
        return !Clear(fields.GetValueOrDefault("paused")) || !Clear(fields.GetValueOrDefault("removed"));

        static bool Clear(string? value) => value is null or "0" || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);
    }

    private Dictionary<Origin, List<Archive>> IndexDownloads(DirectoryInfo downloads, CancellationToken token)
    {
        var index = new Dictionary<Origin, List<Archive>>();
        var count = 0;
        foreach (var sidecar in downloads.EnumerateFiles("*.meta").Take(MaxFiles + 1).OrderBy(file => file.Name, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (++count > MaxFiles) throw new InvalidDataException("Too many download entries.");
            var name = Path.GetFileNameWithoutExtension(sidecar.Name);
            if (!Leaf(name) || !ArchiveReview.Supports(name)) continue;
            var archive = new FileInfo(Path.Combine(downloads.FullName, name));
            if (!archive.Exists) continue;
            CheckEntry(archive);
            if (archive.Length == 0) continue;
            var source = Identify(Metadata(sidecar.FullName), installed: false);
            if (source == null) continue;
            _archives.TryAdd(archive.FullName, (archive.Length, archive.LastWriteTimeUtc.Ticks));
            if (!index.TryGetValue(source, out var matches)) index.Add(source, matches = []);
            matches.Add(new Archive(source, name, archive.Length, archive.LastWriteTimeUtc.Ticks));
        }
        return index;
    }

    private Row FindArchive(Row row, DirectoryInfo downloads, Dictionary<string, string> mod, CancellationToken token)
    {
        var name = mod.GetValueOrDefault("installationFile", "");
        if ((name.Length != 0 && !Leaf(name)) || !downloads.Exists) return row with { Status = Evidence.Missing };
        CheckEntry(downloads);
        if (uint.TryParse(mod.GetValueOrDefault("files/size"), CultureInfo.InvariantCulture, out var count) && count > 1)
            return row with { Status = Evidence.Ambiguous, Detail = name };

        var installed = Identify(mod, installed: true);
        var file = name.Length == 0 ? null : new FileInfo(Path.Combine(downloads.FullName, name));
        if (file?.Exists == true)
        {
            CheckEntry(file);
            _archives.TryAdd(file.FullName, (file.Length, file.LastWriteTimeUtc.Ticks));
            var named = row with { Detail = $"{name} · {ArchiveSize.Format(file.Length)}" };
            if (!ArchiveReview.Supports(name)) return named with { Status = Evidence.Unsupported };
            if (file.Length == 0) return named with { Status = Evidence.Missing };
            var metadata = Metadata(file.FullName + ".meta");
            if (Unavailable(metadata)) return named with { Status = Evidence.Incomplete };
            if (installed == null || Identify(metadata, installed: false) != installed) return named;
        }
        if (installed == null) return row with { Status = Evidence.Missing, Detail = name };

        _downloads ??= IndexDownloads(downloads, token);
        if (!_downloads.TryGetValue(installed, out var choices)) return row with { Status = Evidence.Missing, Detail = name };
        if (choices.Count > 1)
        {
            var detail = string.Join(" · ", choices.Take(3).Select(candidate => candidate.Name)) + (choices.Count > 3 ? " …" : "");
            return row with { Status = Evidence.Ambiguous, Detail = detail };
        }
        var candidate = choices[0];
        return row with
        {
            Status = Evidence.Identifiers,
            Candidate = candidate,
            Detail = $"{candidate.Name} · {ArchiveSize.Format(candidate.Size)}",
        };
    }

    // Compare only a user-selected reference against a fresh, unambiguous row.
    // Opening an archive for hashing never parses entries or launches a tool.
    internal static async Task<bool> CompareAsync(string root, Row row, string reference, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (row is not { Status: Evidence.Identifiers, Candidate: { } candidate } ||
            !Path.IsPathFullyQualified(reference) || !ArchiveReview.Supports(reference) ||
            (OperatingSystem.IsWindows() && Path.GetFullPath(reference).StartsWith(@"\\", StringComparison.Ordinal)))
            throw new InvalidDataException("Expected a local reference archive.");
        VerifyRow();
        var file = new FileInfo(Path.Combine(root, "downloads", candidate.Name));
        var other = new FileInfo(reference);
        if (!Leaf(other.Name) || string.Equals(file.FullName, other.FullName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a separate reference file.");
        var first = Snapshot(file);
        var second = Snapshot(other);
        if (first != (candidate.Size, candidate.Modified)) throw new IOException("Source changed after preview.");
        if (first.Size != second.Size)
        {
            if (first != Snapshot(file) || second != Snapshot(other)) throw new IOException("Archive changed during comparison.");
            VerifyRow();
            return false;
        }
        using var left = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        using var right = other.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        var digest = await SHA256.HashDataAsync(left, token).ConfigureAwait(false);
        var comparison = await SHA256.HashDataAsync(right, token).ConfigureAwait(false);
        if (first != Snapshot(file) || second != Snapshot(other) || left.Position != first.Size || right.Position != second.Size)
            throw new IOException("Archive changed during comparison.");
        VerifyRow();
        return digest.AsSpan().SequenceEqual(comparison);

        void VerifyRow()
        {
            if (!Inspect(root, vortex: false, token).Contains(row)) throw new IOException("Profile changed after preview.");
        }

        static (long Size, long Modified) Snapshot(FileInfo input)
        {
            for (var dir = input.Directory; dir != null; dir = dir.Parent) CheckEntry(dir);
            CheckEntry(input);
            return (input.Length, input.LastWriteTimeUtc.Ticks);
        }
    }
}
