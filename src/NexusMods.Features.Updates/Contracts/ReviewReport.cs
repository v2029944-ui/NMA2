using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusMods.Features.Updates;

public sealed record ReviewReport(int Version, IList<ArchiveSummary> Packages, ReviewTotals Totals, IReadOnlyList<Finding> Findings)
{
    [JsonIgnore]
    public bool CanImport => Totals.Errors == 0 && Packages.Count is > 0 and <= ArchiveReview.MaxCount &&
                             Packages.All(p => p is { Files: > 0, Fingerprint.Length: 64 });

    public async Task ExportAsync(IReadOnlyList<string> paths, Stream output, CancellationToken token)
    {
        // Intentionally omit source directories, user name, account, game path and profile.
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(output);
        if (paths.Count != Packages.Count)
            throw new ArgumentException("Select one file for each reviewed archive.", nameof(paths));
        await JsonSerializer.SerializeAsync(output, new
        {
            version = Version,
            archives = paths.Select((p, i) => new { name = Path.GetFileName(p), summary = Packages[i] }),
            totals = Totals,
            findings = Findings,
            truncated = Totals.Count > Findings.Count,
        }, ArchiveReview.ExportJson, token).ConfigureAwait(false);
    }
}
