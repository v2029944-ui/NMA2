using System.Security.Cryptography;
using NexusMods.Features.Updates;

namespace NexusMods.App.UI.Workbench;

/// <summary>
/// Reuse the last complete scan only if every input still matches in order. Conflicts and
/// dependencies depend on the whole batch, so per-file cached findings would be incorrect.
/// </summary>
internal sealed class ArchiveReviewer : IArchiveReview
{
    private sealed record Snapshot(string[] Formats, long[] Lengths, ReviewReport Report);
    private Snapshot? _last;
    private readonly Func<IReadOnlyList<string>, CancellationToken, IProgress<int>?, Task<ReviewReport>> _scan;

    public ArchiveReviewer() : this(ArchiveReview.ScanAsync) { }

    internal ArchiveReviewer(Func<IReadOnlyList<string>, CancellationToken, IProgress<int>?, Task<ReviewReport>> scan)
        => _scan = scan;

    public async Task<ReviewReport> ScanAsync(IReadOnlyList<string> files, CancellationToken token,
        IProgress<int>? progress = null)
    {
        if (files.Count is < 1 or > ArchiveReview.MaxCount) throw new ArgumentOutOfRangeException(nameof(files));
        token.ThrowIfCancellationRequested();
        var paths = files.ToArray();
        var formats = paths.Select(path => Path.GetExtension(path)).ToArray();
        var previous = Volatile.Read(ref _last);
        using var inputs = await Task.Run(() => ArchiveReview.InputFiles.Open(paths, token), token).ConfigureAwait(false);
        var lengths = inputs.Streams.Select(file => file.Length).ToArray();
        if (previous != null && previous.Formats.SequenceEqual(formats, StringComparer.OrdinalIgnoreCase) &&
            previous.Lengths.SequenceEqual(lengths) && await MatchesAsync(previous.Report, inputs, token).ConfigureAwait(false))
        {
            progress?.Report(paths.Length - 1);
            return Copy(previous.Report);
        }

        var report = await _scan(paths, token, progress).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (report.CanImport && report.Version == ArchiveReview.Protocol && report.Packages.Count == paths.Length)
            Volatile.Write(ref _last, new Snapshot(formats, lengths, Copy(report)));
        return report;
    }

    private static async Task<bool> MatchesAsync(ReviewReport report, ArchiveReview.InputFiles inputs, CancellationToken token)
    {
        for (var i = 0; i < inputs.Streams.Count; i++)
        {
            var hash = await SHA256.HashDataAsync(inputs.Streams[i], token).ConfigureAwait(false);
            if (!Convert.ToHexString(hash).Equals(report.Packages[i].Fingerprint, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    // The wire protocol uses arrays. Do not share mutable arrays with a caller or a later scan.
    private static ReviewReport Copy(ReviewReport report) => report with
    {
        Packages = report.Packages.Select(p => p with { Mods = [.. p.Mods] }).ToArray(),
        Findings = report.Findings.Select(f => f with { Sources = [.. f.Sources] }).ToArray(),
    };

    public Task<IDisposable> LockVerifiedAsync(IReadOnlyList<string> files, ReviewReport report, CancellationToken token)
        => ArchiveReview.LockVerifiedAsync(files, report, token);
}
