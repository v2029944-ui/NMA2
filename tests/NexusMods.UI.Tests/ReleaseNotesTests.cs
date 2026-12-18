using System.Globalization;
using NexusMods.App.UI.Pages.Changelog;
using NexusMods.Sdk.Localization;

namespace NexusMods.UI.Tests;

public sealed class ReleaseNotesTests
{
    [Fact]
    public void PlainHeadingsAndDatesBothDelimitIndividualSections()
    {
        const string current = "# v0.5.3\r\n\r\n## NMA2\r\n\r\n- Notes\r\n";
        const string previous = "# v0.5.2 2026-01-01\n- Earlier\n";
        const string first = "# v0.3.0";
        var log = ParsedChangelog.Parse(current + previous + first);
        Assert.Equal(3, log.Versions.Length);
        Assert.Equal(current, log.GetVersionSection(new Version(0, 5, 3, 0)));
        Assert.Equal(previous, log.GetVersionSection(new Version(0, 5, 2)));
        Assert.Equal(first, log.GetVersionSection(new Version(0, 3, 0)));
        Assert.Null(log.GetVersionSection(new Version(0, 5, 3, 1)));
        Assert.Null(log.GetVersionSection(new Version(0, 5)));
    }

    [Fact]
    public void NonVersionHeadingsCannotCrashThePageOrLeakIntoAnotherSection()
    {
        const string section = "# v1.2.3.4\n- Keep\n";
        var log = ParsedChangelog.Parse("# Introduction\n" + section + "# vNext to come\n- Preview\n# v0.3.0\n");
        Assert.Equal(2, log.Versions.Length);
        Assert.Equal(section, log.GetVersionSection(new Version(1, 2, 3, 4)));
        Assert.Null(log.GetVersionSection(new Version(1, 2, 3)));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ru")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("it")]
    [InlineData("pl")]
    [InlineData("pt-BR")]
    [InlineData("tr-TR")]
    [InlineData("uk")]
    public void CurrentAndHistoricalNotesAreAvailableInEachLanguage(string language)
    {
        var text = UiText.ResourceManager.GetString(nameof(UiText.ReleaseNotes), CultureInfo.GetCultureInfo(language));
        Assert.False(string.IsNullOrWhiteSpace(text));
        var log = ParsedChangelog.Parse(text);
        var current = log.GetVersionSection(new Version(0, 5, 3));
        Assert.NotNull(current);
        Assert.Contains("NMA2", current, StringComparison.Ordinal);
        Assert.DoesNotContain("# v0.3.0", current, StringComparison.Ordinal);
        Assert.NotNull(log.GetVersionSection(new Version(0, 5, 2)));
        var previous = log.GetVersionSection(new Version(0, 3, 0));
        Assert.NotNull(previous);
        Assert.Contains("Premium", previous, StringComparison.Ordinal);
    }
}
