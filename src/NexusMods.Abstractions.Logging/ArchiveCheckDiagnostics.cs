using System.Globalization;
using NLog;

namespace NexusMods.Abstractions.Logging;

/// <summary>Session-local archive diagnostics. Holds only the latest immutable set of public facts.</summary>
public sealed class ArchiveCheckDiagnostics
{
    internal const string LoggerName = "NexusMods.Games.ArchiveCheck";
    private readonly Logger _logger;
    private ArchiveCheckSnapshot? _last;

    public ArchiveCheckDiagnostics() : this(LogManager.GetLogger(LoggerName)) { }

    internal ArchiveCheckDiagnostics(Logger logger) => _logger = logger;

    internal ArchiveCheckSnapshot? Latest => Volatile.Read(ref _last);

    /// <summary>Stable, culture-independent outcome code for the review screen and diagnostic reports.</summary>
    public static string Code(ArchiveCheckOutcome outcome) => outcome switch
    {
        ArchiveCheckOutcome.Complete => "RE_ARCHIVE_COMPLETE",
        ArchiveCheckOutcome.Incomplete => "RE_ARCHIVE_INCOMPLETE",
        ArchiveCheckOutcome.Changed => "RE_ARCHIVE_CHANGED",
        ArchiveCheckOutcome.Missing => "RE_ARCHIVE_MISSING",
        ArchiveCheckOutcome.AccessDenied => "RE_ACCESS_DENIED",
        ArchiveCheckOutcome.InvalidPath => "RE_PATH_UNSAFE",
        ArchiveCheckOutcome.Link => "RE_ARCHIVE_LINK",
        ArchiveCheckOutcome.RepeatedName => "RE_TARGET_DUPLICATE",
        ArchiveCheckOutcome.Encrypted => "RE_ARCHIVE_ENCRYPTED",
        ArchiveCheckOutcome.Corrupt => "RE_ARCHIVE_CORRUPT",
        ArchiveCheckOutcome.LimitExceeded => "RE_ARCHIVE_LIMIT",
        ArchiveCheckOutcome.Unsupported => "RE_ARCHIVE_UNSUPPORTED",
        ArchiveCheckOutcome.TimedOut => "RE_ARCHIVE_TIMEOUT",
        ArchiveCheckOutcome.Cancelled => "RE_ARCHIVE_CANCELLED",
        ArchiveCheckOutcome.ReadFailure => "RE_ARCHIVE_READ_FAILED",
        ArchiveCheckOutcome.WorkerFailure => "RE_ARCHIVE_WORKER_FAILED",
        ArchiveCheckOutcome.Ambiguous => "RE_LAYOUT_AMBIGUOUS",
        ArchiveCheckOutcome.NativeBlocked => "RE_NATIVE_BLOCKED",
        ArchiveCheckOutcome.Protected => "RE_FILE_PROTECTED",
        ArchiveCheckOutcome.Empty => "RE_ARCHIVE_EMPTY",
        ArchiveCheckOutcome.Nested => "RE_ARCHIVE_NESTED",
        ArchiveCheckOutcome.InvalidDescription => "RE_METADATA_INVALID",
        ArchiveCheckOutcome.InvalidCover => "RE_COVER_INVALID",
        ArchiveCheckOutcome.NoPayload => "RE_NO_PAYLOAD",
        ArchiveCheckOutcome.WrongGame => "RE_WRONG_GAME",
        ArchiveCheckOutcome.Mixed => "RE_MIXED_UNVERIFIED",
        ArchiveCheckOutcome.UnsupportedMetadata => "RE_METADATA_UNSUPPORTED",
        ArchiveCheckOutcome.Busy => "RE_FILE_BUSY",
        ArchiveCheckOutcome.PakInvalid => "RE_PAK_INVALID",
        ArchiveCheckOutcome.PakContent => "RE_PAK_CONTENT_UNKNOWN",
        ArchiveCheckOutcome.LuaExecution => "RE_LUA_EXECUTION",
        ArchiveCheckOutcome.LuaLayout => "RE_LUA_LAYOUT_UNKNOWN",
        ArchiveCheckOutcome.InvalidHomepage => "RE_HOMEPAGE_INVALID",
        ArchiveCheckOutcome.RulesMissing => "RE_RULES_MISSING",
        ArchiveCheckOutcome.SelectionRequired => "RE_GAME_SELECTION_REQUIRED",
        ArchiveCheckOutcome.Unknown => "RE_COMPONENT_UNKNOWN",
        ArchiveCheckOutcome.AmbiguousName => "RE_ARCHIVE_AMBIGUOUS_NAME",
        ArchiveCheckOutcome.InvalidResponse => "RE_ARCHIVE_INVALID_RESPONSE",
        _ => "RE_UNVERIFIED",
    };

    public void Record(Guid operation, ArchiveCheckOutcome outcome, int? entries, long? bytes, TimeSpan elapsed)
    {
        if (operation == Guid.Empty || !Enum.IsDefined(outcome) || entries is < 0 || bytes is < 0 || elapsed < TimeSpan.Zero)
            return;

        var snapshot = new ArchiveCheckSnapshot(operation, outcome, entries, bytes, elapsed.Ticks / TimeSpan.TicksPerMillisecond);
        Volatile.Write(ref _last, snapshot);
        _logger.Info(CultureInfo.InvariantCulture, "{0}", snapshot.Format());
    }
}
