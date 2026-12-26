using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Logging;
using NexusMods.App.UI.Windows;
using NexusMods.MnemonicDB.Abstractions;

namespace NexusMods.UI.Tests;

public sealed class ArchiveCheckReportTests
{
    [Fact]
    public void InvalidOrMissingMeasurementsCannotTurnIntoAnInventedSuccess()
    {
        using var capture = new ArchiveCheckTestLog();
        var diagnostics = capture.Diagnostics;
        var id = Guid.NewGuid();
        diagnostics.Record(Guid.Empty, ArchiveCheckOutcome.Complete, 11, 22, TimeSpan.Zero);
        diagnostics.Record(id, (ArchiveCheckOutcome)int.MaxValue, 11, 22, TimeSpan.Zero);
        diagnostics.Record(id, ArchiveCheckOutcome.Complete, -1, 22, TimeSpan.Zero);
        diagnostics.Record(id, ArchiveCheckOutcome.Complete, 11, -1, TimeSpan.Zero);
        diagnostics.Record(id, ArchiveCheckOutcome.Complete, 11, 22, TimeSpan.FromTicks(-1));
        Assert.Empty(capture.Lines);
        var empty = SupportBundle.Capture(new Version(1, 0), [], [], null, null, null, diagnostics);
        Assert.False(empty.HasArchiveCheck);

        diagnostics.Record(id, ArchiveCheckOutcome.TimedOut, null, null, TimeSpan.FromMilliseconds(43));
        var expected = $"ArchiveCheck RE_ARCHIVE_TIMEOUT operation {id:D} elapsedMs 43 entries - bytes -";
        Assert.EndsWith(expected, Assert.Single(capture.Lines));
        var report = SupportBundle.Capture(new Version(1, 0), [], [], null, null, null, diagnostics);
        var selection = new SupportSections(false, false, false, false, false);
        Assert.DoesNotContain("ArchiveCheck", report.Summary(selection));
        Assert.Contains(expected, report.Summary(selection with { ArchiveCheck = true }));
        Assert.False(empty.HasArchiveCheck);
    }

    [Fact]
    public void LatestSnapshotStaysFrozenAndVisibleBeforeTheLongSummaryIsTruncated()
    {
        using var capture = new ArchiveCheckTestLog();
        var id = Guid.NewGuid();
        var diagnostics = capture.Diagnostics;
        diagnostics.Record(id, ArchiveCheckOutcome.Protected, 5, 4096, TimeSpan.FromMilliseconds(73));
        var counts = Enumerable.Range(0, 120).Select(i => ($"Game {i}", 3, 2));
        var report = SupportBundle.Capture(new Version(1, 2), [], counts, null, null, null, diagnostics);
        var selected = new SupportSections { ArchiveCheck = true };
        var later = Guid.NewGuid();
        diagnostics.Record(later, ArchiveCheckOutcome.Complete, 0, 0, TimeSpan.Zero);

        var line = $"ArchiveCheck RE_FILE_PROTECTED operation {id:D} elapsedMs 73 entries 5 bytes 4096";
        Assert.True(report.HasArchiveCheck);
        Assert.Contains(line, report.Preview(selected));
        Assert.Contains("…", report.Preview(selected));
        Assert.DoesNotContain("Game 119 ", report.Preview(selected));
        Assert.Contains("Game 119 ", report.Summary(selected));
        Assert.DoesNotContain(later.ToString("D"), report.Summary(selected));
        Assert.DoesNotContain(id.ToString("D"), report.Summary(selected with { ArchiveCheck = false }));
        var next = SupportBundle.Capture(new Version(1, 2), [], [], null, null, null, diagnostics);
        Assert.DoesNotContain(id.ToString("D"), next.Summary(selected));
        Assert.Contains($"RE_ARCHIVE_COMPLETE operation {later:D} elapsedMs 0 entries 0 bytes 0", next.Summary(selected));
    }

    [Fact]
    public void FailureReadingTheDatabaseNeverLogsPrivateExceptionText()
    {
        const string marker = "PrivateProfileFailure";
        using var capture = new ArchiveCheckTestLog();
        using var services = new ServiceCollection()
            .AddSingleton<IConnection>(_ => throw new IOException($@"C:\Users\{marker}\mods", new Exception(marker)))
            .AddSingleton(capture.Diagnostics)
            .BuildServiceProvider();
        var id = Guid.NewGuid();
        capture.Diagnostics.Record(id, ArchiveCheckOutcome.ReadFailure, null, 810, TimeSpan.FromMilliseconds(13));
        var actions = new SupportActions(services, drivers: () => [new Version(40, 3)], warnings: capture.Warnings);
        var report = actions.Capture(attachments: false);
        var selected = new SupportSections { ArchiveCheck = true };
        var warning = Assert.Single(capture.Lines, line => line.Contains("[WARN]", StringComparison.Ordinal));
        Assert.EndsWith("Profile totals unavailable for local diagnostics (IOException)", warning);
        Assert.DoesNotContain(marker, warning);
        Assert.DoesNotContain(@"C:\Users\", warning);
        Assert.False(report.HasProfiles);
        Assert.Contains("GPU driver 40.3", report.Summary(selected));
        Assert.Contains($"RE_ARCHIVE_READ_FAILED operation {id:D}", report.Summary(selected));
        Assert.DoesNotContain(marker, report.Summary(selected));
        Assert.DoesNotContain(marker, report.Preview(selected));
    }
}
