using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Logging;
using NexusMods.Games.REEngine;
using NexusMods.Sdk.Localization;

namespace NexusMods.Games.DragonsDogma2;

/// <summary>Projects the verified archive tree into a disposable UI session, never a library import.</summary>
internal sealed class DragonsDogma2Archives(ArchiveCheckDiagnostics? diagnostics) : GameArchiveSource
{
    private static readonly RePackageOrigin Origin = new(null, ExplicitSelection: true);
    private static readonly SemaphoreSlim Reader = new(1, 1);

    protected override async Task<ArchiveInspection> InspectAsync(string path, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var operation = Guid.NewGuid();
        var outcome = ArchiveCheckOutcome.ReadFailure;
        RePackageRead? read = null;
        var entered = false;
        try
        {
            // Bound the number of simultaneous large answers and tree projections across all windows.
            await Reader.WaitAsync(cancellationToken).ConfigureAwait(false);
            entered = true;
            read = await RePackageReader.ReadAsync(path, cancellationToken).ConfigureAwait(false);
            var plan = RePackageInspector.Inspect(DragonsDogma2Game.Packages, read.Tree, Origin, cancellationToken);
            var status = read.Status == RePackageReadStatus.Complete && !plan.Complete
                ? RePackageReadStatus.Incomplete : read.Status;
            var reason = PackageOutcome.For(status, plan.Issues.FirstOrDefault()?.Code);
            var result = Describe(path, read, plan, status, reason, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            outcome = reason;
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = ArchiveCheckOutcome.Cancelled;
            throw;
        }
        finally
        {
            if (entered) Reader.Release();
            diagnostics?.Record(operation, outcome, read?.EntryCount, read?.SourceBytes, Stopwatch.GetElapsedTime(started));
        }
    }

    private static ArchiveInspection Describe(string path, RePackageRead read, RePackagePlan plan,
        RePackageReadStatus status, ArchiveCheckOutcome outcome, CancellationToken token)
    {
        var complete = status == RePackageReadStatus.Complete;
        var metadata = plan.Metadata;
        var facts = ImmutableArray.CreateBuilder<InspectionFact>();
        facts.Add(new InspectionFact(UiText.InspectRules, DragonsDogma2Game.Installation.RulesVersion));
        if (plan.Wrapper != null) facts.Add(new InspectionFact(UiText.PkgWrapper, plan.Wrapper));
        if (plan.HasPak) facts.Add(new InspectionFact("PAK", UiText.InspectUnknownMode));
        foreach (var issue in plan.Issues.DistinctBy(i => i.Code, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            facts.Add(new InspectionFact(issue.Code, PackageText.Issue(issue.Code)));
        }

        var cover = metadata.Cover;
        return new ArchiveInspection
        {
            Name = metadata.Name is { } name ? DisplayName(name) : DisplayName(Path.GetFileName(path)),
            Author = metadata.Author is { } author ? DisplayName(author) : null,
            Version = metadata.Version is { } version ? DisplayName(version) : null,
            Description = metadata.Description is { Length: > 4096 } overview ? overview[..4096] + "…" : metadata.Description,
            Homepage = complete ? metadata.Homepage : null,
            Status = PackageText.Read(status),
            PrimaryMessage = plan.Issues.FirstOrDefault() is { } primary ? PackageText.Issue(primary.Code) : null,
            ReasonCode = ArchiveCheckDiagnostics.Code(outcome),
            Complete = complete,
            DeclaredCount = read.EntryCount,
            ExpandedBytes = read.ExpandedBytes,
            SourceBytes = read.SourceBytes,
            Sha256 = plan.Sha256,
            Information = facts.ToImmutable(),
            Lines = Lines(plan, token),
            Cover = complete && cover?.ReadCoverAsync is { } fetch ? new ArchiveCover(cover.Name, fetch) : null,
        };
    }

    private static ImmutableArray<ArchiveInspectionLine> Lines(RePackagePlan plan, CancellationToken token)
    {
        // A single parent may collide with many children. Index both ends and keep references, not copies of names.
        var causes = new Dictionary<RePackageEntry, List<RePackageIssue>>(ReferenceEqualityComparer.Instance);
        foreach (var issue in plan.Issues)
        {
            token.ThrowIfCancellationRequested();
            Add(issue.Entry, issue);
            Add(issue.Other, issue);
        }

        var names = new Dictionary<RePackageEntry, string>(plan.Items.Length, ReferenceEqualityComparer.Instance);
        foreach (var item in plan.Items)
        {
            token.ThrowIfCancellationRequested();
            names[item.Entry] = DisplayName(item.Entry.Name);
        }

        var result = ImmutableArray.CreateBuilder<ArchiveInspectionLine>(plan.Items.Length);
        foreach (var item in plan.Items)
        {
            token.ThrowIfCancellationRequested();
            var entry = item.Entry;
            var issues = causes.GetValueOrDefault(entry);
            var peer = issues?.FirstOrDefault(i => i.Entry != null && i.Other != null);
            var other = peer is null ? null : ReferenceEquals(peer.Entry, entry) ? peer.Other : peer.Entry;
            var section = Section(item, issues);
            var role = PackageText.Role(item.Role);
            var message = issues == null ? role : string.Join(Environment.NewLine,
                issues.DistinctBy(i => i.Code, StringComparer.Ordinal).Select(i => PackageText.Issue(i.Code)));
            result.Add(new ArchiveInspectionLine(entry.Ordinal, names[entry], item.Destination, entry.Size, role, section,
                message, entry.Sha256)
            {
                RelatedOrdinal = other?.Ordinal,
                RelatedName = other == null ? null : names.GetValueOrDefault(other),
            });
        }

        return result.MoveToImmutable();

        void Add(RePackageEntry? entry, RePackageIssue reason)
        {
            if (entry == null) return;
            if (!causes.TryGetValue(entry, out var list)) causes.Add(entry, list = []);
            list.Add(reason);
        }
    }

    private static ArchiveSection Section(RePlannedEntry item, List<RePackageIssue>? reasons)
    {
        if (reasons?.Exists(i => i.Severity == RePackageSeverity.Blocked) == true) return ArchiveSection.Review;
        if (item.Destination is not null) return ArchiveSection.Destinations;
        if (reasons?.Exists(i => i.Severity == RePackageSeverity.PreviewOnly) == true) return ArchiveSection.Review;
        return item.Role is RePackageRole.Directory or RePackageRole.Metadata ? ArchiveSection.Description : ArchiveSection.Review;
    }

    private static string DisplayName(string name)
    {
        // An invalid path must remain legible without changing the visual order or inserting a row of its own.
        if (name.Length > 1024) name = name[..1024] + "…";
        if (!name.Any(NeedsEscape)) return name;
        var text = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (NeedsEscape(c)) text.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
            else text.Append(c);
        }

        return text.ToString();
    }

    private static bool NeedsEscape(char c) => char.GetUnicodeCategory(c) is
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
