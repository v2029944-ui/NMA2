using System.Globalization;

namespace NexusMods.Abstractions.Logging;

internal sealed record ArchiveCheckSnapshot(Guid Operation, ArchiveCheckOutcome Outcome, int? Entries, long? Bytes, long ElapsedMs)
{
    // Keep the ID separated from its label. A continuous opaque value is removed by LogPrivacy.
    internal string Format()
    {
        var count = Entries?.ToString(CultureInfo.InvariantCulture) ?? "-";
        var size = Bytes?.ToString(CultureInfo.InvariantCulture) ?? "-";
        var code = ArchiveCheckDiagnostics.Code(Outcome);
        return FormattableString.Invariant($"ArchiveCheck {code} operation {Operation:D} elapsedMs {ElapsedMs} entries {count} bytes {size}");
    }
}
