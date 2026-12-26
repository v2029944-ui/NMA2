using NexusMods.Abstractions.Logging;
using NexusMods.Games.REEngine;

namespace NexusMods.Games.DragonsDogma2;

/// <summary>Use a closed set for both the on-screen reason and local support report. Never log a package string.</summary>
internal static class PackageOutcome
{
    internal static ArchiveCheckOutcome For(RePackageReadStatus status, string? issue) => status switch
    {
        RePackageReadStatus.Complete => PrimaryIssue(issue),
        RePackageReadStatus.Incomplete => ArchiveCheckOutcome.Incomplete,
        RePackageReadStatus.Missing => ArchiveCheckOutcome.Missing,
        RePackageReadStatus.UnsafePath => ArchiveCheckOutcome.InvalidPath,
        RePackageReadStatus.AccessDenied => ArchiveCheckOutcome.AccessDenied,
        RePackageReadStatus.Busy => ArchiveCheckOutcome.Busy,
        RePackageReadStatus.Unreadable => ArchiveCheckOutcome.ReadFailure,
        RePackageReadStatus.Changed => ArchiveCheckOutcome.Changed,
        RePackageReadStatus.Unsupported => ArchiveCheckOutcome.Unsupported,
        RePackageReadStatus.Empty => ArchiveCheckOutcome.Empty,
        RePackageReadStatus.Link => ArchiveCheckOutcome.Link,
        RePackageReadStatus.AmbiguousName => ArchiveCheckOutcome.AmbiguousName,
        RePackageReadStatus.RepeatedName => ArchiveCheckOutcome.RepeatedName,
        RePackageReadStatus.Encrypted => ArchiveCheckOutcome.Encrypted,
        RePackageReadStatus.Corrupt => ArchiveCheckOutcome.Corrupt,
        RePackageReadStatus.LimitExceeded => ArchiveCheckOutcome.LimitExceeded,
        RePackageReadStatus.WorkerUnavailable => ArchiveCheckOutcome.WorkerFailure,
        RePackageReadStatus.InvalidResponse => ArchiveCheckOutcome.InvalidResponse,
        RePackageReadStatus.TimedOut => ArchiveCheckOutcome.TimedOut,
        _ => ArchiveCheckOutcome.Unverified,
    };

    private static ArchiveCheckOutcome PrimaryIssue(string? issue) => issue switch
    {
        null => ArchiveCheckOutcome.Complete,
        RePackageIssueCode.RulesMissing => ArchiveCheckOutcome.RulesMissing,
        RePackageIssueCode.WrongGame => ArchiveCheckOutcome.WrongGame,
        RePackageIssueCode.SelectionRequired => ArchiveCheckOutcome.SelectionRequired,
        RePackageIssueCode.ArchiveIncomplete => ArchiveCheckOutcome.Incomplete,
        RePackageIssueCode.ArchiveLimit => ArchiveCheckOutcome.LimitExceeded,
        RePackageIssueCode.Encrypted => ArchiveCheckOutcome.Encrypted,
        RePackageIssueCode.Corrupt => ArchiveCheckOutcome.Corrupt,
        RePackageIssueCode.Nested => ArchiveCheckOutcome.Nested,
        RePackageIssueCode.UnsafePath => ArchiveCheckOutcome.InvalidPath,
        RePackageIssueCode.Duplicate => ArchiveCheckOutcome.RepeatedName,
        RePackageIssueCode.Ambiguous => ArchiveCheckOutcome.Ambiguous,
        RePackageIssueCode.NativeBlocked => ArchiveCheckOutcome.NativeBlocked,
        RePackageIssueCode.Unknown => ArchiveCheckOutcome.Unknown,
        RePackageIssueCode.NoPayload => ArchiveCheckOutcome.NoPayload,
        RePackageIssueCode.LuaLayout => ArchiveCheckOutcome.LuaLayout,
        RePackageIssueCode.LuaExecution => ArchiveCheckOutcome.LuaExecution,
        RePackageIssueCode.Protected => ArchiveCheckOutcome.Protected,
        RePackageIssueCode.PakInvalid => ArchiveCheckOutcome.PakInvalid,
        RePackageIssueCode.PakContent => ArchiveCheckOutcome.PakContent,
        RePackageIssueCode.Mixed => ArchiveCheckOutcome.Mixed,
        RePackageIssueCode.InvalidDescription => ArchiveCheckOutcome.InvalidDescription,
        RePackageIssueCode.UnsupportedMetadata => ArchiveCheckOutcome.UnsupportedMetadata,
        RePackageIssueCode.InvalidCover => ArchiveCheckOutcome.InvalidCover,
        RePackageIssueCode.InvalidHomepage => ArchiveCheckOutcome.InvalidHomepage,
        _ => ArchiveCheckOutcome.Unverified,
    };
}
