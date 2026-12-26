using NexusMods.App.UI;
using Xunit;

namespace NexusMods.UI.Tests;

public sealed class ArchiveOperationPrivacyTests
{
    [Fact]
    public async Task UnexpectedLocalReadAndDialogFailuresDoNotLogSourceData()
    {
        const string marker = "FixtureOnly218";
        using var diagnostics = new ArchiveCheckTestLog();
        var original = new InvalidCastException("INI name=" + marker, new IOException("script " + marker));
        var reporting = new IOException("local folder " + marker);
        Exception? observed = null;
        await UiOperation.ObserveAsync(() => Task.FromException(original), "ReadPackage", error =>
        {
            observed = error;
            return Task.FromException(reporting);
        }, diagnostics.Warnings, localInspection: true);

        Assert.Same(original, observed);
        Assert.Collection(diagnostics.Lines,
            line =>
            {
                Assert.Contains("ReadPackage", line);
                Assert.Contains(nameof(InvalidCastException), line);
                Assert.DoesNotContain(marker, line);
            },
            line =>
            {
                Assert.Contains(nameof(IOException), line);
                Assert.DoesNotContain(marker, line);
            });
    }

    [Fact]
    public async Task LeavingThePageIsNotReportedAsAReadFailure()
    {
        using var diagnostics = new ArchiveCheckTestLog();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var shown = 0;
        await UiOperation.ObserveAsync(() => Task.FromCanceled(cancelled.Token), "ReadPackage", _ =>
        {
            shown++;
            return Task.CompletedTask;
        }, diagnostics.Warnings, localInspection: true);

        Assert.Equal(0, shown);
        Assert.Empty(diagnostics.Lines);
    }
}
