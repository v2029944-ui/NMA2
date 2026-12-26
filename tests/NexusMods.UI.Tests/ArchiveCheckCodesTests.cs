using System.Globalization;
using NexusMods.Abstractions.Logging;

namespace NexusMods.UI.Tests;

public sealed class ArchiveCheckCodesTests
{
    [Fact]
    public void PublicOutcomeCodesStayDistinctAndMatchTheLogAndReviewedReportInRussian()
    {
        var previous = CultureInfo.CurrentCulture;
        var previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ru-RU");
            using var capture = new ArchiveCheckTestLog();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var outcome in Enum.GetValues<ArchiveCheckOutcome>())
            {
                var code = ArchiveCheckDiagnostics.Code(outcome);
                Assert.Matches(@"\ARE_[A-Z][A-Z0-9_]{0,47}\z", code);
                Assert.DoesNotContain(code, seen);
                seen.Add(code);
                var id = Guid.NewGuid();
                capture.Diagnostics.Record(id, outcome, 3, 6543210, TimeSpan.FromTicks(1234567));
                var line = $"ArchiveCheck {code} operation {id:D} elapsedMs 123 entries 3 bytes 6543210";
                Assert.EndsWith(line, capture.Lines.Last());
                var report = SupportBundle.Capture(new Version(1, 2), [], [], null, null, null, capture.Diagnostics);
                Assert.StartsWith(line, report.Summary(new SupportSections { ArchiveCheck = true }));
                Assert.DoesNotContain(id.ToString("D"), report.Preview(new SupportSections()));
            }
            Assert.Equal(seen.Count, capture.Lines.Length);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    [Fact]
    public void PackageAndEnvironmentFailuresKeepTheirStableCodes()
    {
        Assert.Equal("RE_ACCESS_DENIED", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.AccessDenied));
        Assert.Equal("RE_FILE_BUSY", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.Busy));
        Assert.Equal("RE_PAK_INVALID", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.PakInvalid));
        Assert.Equal("RE_PAK_CONTENT_UNKNOWN", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.PakContent));
        Assert.Equal("RE_LUA_EXECUTION", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.LuaExecution));
        Assert.Equal("RE_LUA_LAYOUT_UNKNOWN", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.LuaLayout));
        Assert.Equal("RE_HOMEPAGE_INVALID", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.InvalidHomepage));
        Assert.Equal("RE_RULES_MISSING", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.RulesMissing));
        Assert.Equal("RE_GAME_SELECTION_REQUIRED", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.SelectionRequired));
        Assert.Equal("RE_COMPONENT_UNKNOWN", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.Unknown));
        Assert.Equal("RE_ARCHIVE_AMBIGUOUS_NAME", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.AmbiguousName));
        Assert.Equal("RE_ARCHIVE_INVALID_RESPONSE", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.InvalidResponse));
        Assert.Equal("RE_UNVERIFIED", ArchiveCheckDiagnostics.Code(ArchiveCheckOutcome.Unverified));
        Assert.Equal("RE_UNVERIFIED", ArchiveCheckDiagnostics.Code((ArchiveCheckOutcome)int.MinValue));
    }
}
